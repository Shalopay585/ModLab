# Optional sealed guest. No installation, network adapter, mapped host path,
# clipboard, guest file-copy service, or commands supplied by the request.
param([switch]$Probe)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$base=Join-Path $PSScriptRoot 'worker'
$disk=Join-Path $base 'clean.vhdx'
$account=Join-Path $base 'guest.xml'
$requirements=@()
foreach($tool in 'New-VM','New-VHD','Get-VMNetworkAdapter','Start-VM','Remove-VM') {
    if(!(Get-Command $tool -ErrorAction SilentlyContinue)) { $requirements+=$tool }
}
foreach($path in $disk,$account,"$disk.sha256") {
    if(!(Test-Path -LiteralPath $path -PathType Leaf)) { $requirements+=[IO.Path]::GetFileName($path) }
}
if($requirements.Count){throw "Disposable worker unavailable. Missing $($requirements -join ', ')"}
if((Get-FileHash -LiteralPath $disk -Algorithm SHA256).Hash -ne [IO.File]::ReadAllText("$disk.sha256").Trim()) { throw 'Unrecognized guest image' }
if((Get-Item -LiteralPath $base).Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Linked guest directory'}
if($Probe){'Worker prerequisites present. No guest launch performed.';return}
# Input is one canonical approved source snapshot from CompilerProcess.
$reader=[IO.StreamReader]::new([Console]::OpenStandardInput(),[Text.Encoding]::UTF8)
$payload=$reader.ReadLine()
$cancel=$reader.ReadLineAsync()
if(!$payload -or $payload.Length -gt 262144){throw 'No bounded compiler input'}
$stamp=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'author/version.txt')).Trim()
if($stamp -notmatch '^[A-F0-9]{64}$'){throw 'Invalid game version'}
$credential=Import-Clixml -LiteralPath $account
if($credential -isnot [pscredential]){throw 'Missing private guest account'}
$name='ModLab-'+[guid]::NewGuid().ToString('N')
$work=(New-Item -ItemType Directory -Path (Join-Path $base $name)).FullName
$diff=Join-Path $work 'scratch.vhdx'
$vm=$session=$task=$null
try {
    if($cancel.IsCompleted){throw "Cancelled"}
    $null=New-VHD -Path $diff -ParentPath $disk -Differencing
    $vm=New-VM -Name $name -Path $work -VHDPath $diff -Generation 2 -MemoryStartupBytes 4GB
    Set-VM -VM $vm -AutomaticCheckpointsEnabled $false -AutomaticStartAction Nothing -AutomaticStopAction TurnOff -ProcessorCount 2
    Get-VMNetworkAdapter -VM $vm | Remove-VMNetworkAdapter -Confirm:$false
    if(Get-VMNetworkAdapter -VM $vm){throw 'Guest NIC present'}
    $null=Start-VM -VM $vm
    $end=[datetime]::UtcNow.AddSeconds(110)
    do {
        if($cancel.IsCompleted){throw "Cancelled"}
        try { $session=New-PSSession -VMId $vm.Id -Credential $credential -ErrorAction Stop }
        catch { Start-Sleep -Milliseconds 700 }
    } until($session -or [datetime]::UtcNow -gt $end)
    if(!$session){throw 'Guest readiness timeout'}
    $task=Invoke-Command -Session $session -AsJob -ArgumentList $stamp,$payload -ScriptBlock {
        param($version,$data)
        $ErrorActionPreference='Stop'
        if(Get-NetAdapter -Physical -ErrorAction SilentlyContinue){throw 'Unexpected guest network'}
        if(Test-Path "$env:USERPROFILE\.codex"){throw 'Unexpected login'}
        if([IO.File]::ReadAllText('C:\ModLab\author\version.txt').Trim() -ne $version){throw 'Stale image'}
        if(Test-Path 'C:\ModLab\state'){throw 'Unexpected user state'}
        $OutputEncoding=New-Object Text.UTF8Encoding($false)
        $answer=$data | & C:\ModLab\ModHost.exe --compile
        if($LASTEXITCODE -or !$answer -or $answer.Length -gt 524288){throw 'Rejected guest output'}
        $answer
    }
    $until=[datetime]::UtcNow.AddSeconds(25)
    while(!(Wait-Job $task -Timeout 1)){
        if($cancel.IsCompleted -or [datetime]::UtcNow -gt $until){throw 'Cancelled or timed out'}
    }
    $output=Receive-Job $task -ErrorAction Stop
    if($output -isnot [string] -or $output.Length -gt 524288){throw 'Bad response'}
} finally {
    if($vm) {
        if((Get-VM -Id $vm.Id).State -ne 'Off') { Stop-VM -VM $vm -TurnOff -Force -Confirm:$false }
        Remove-VM -VM $vm -Force -Confirm:$false
    }
    if($session){Remove-PSSession -Session $session -ErrorAction SilentlyContinue}
    if(Test-Path -LiteralPath $diff) {
        $resolved=(Resolve-Path -LiteralPath $diff).Path
        if($resolved -ne (Join-Path $work 'scratch.vhdx') -or (Split-Path $work) -ne (Get-Item $base).FullName){throw 'Unexpected guest disk path'}
        Remove-Item -LiteralPath $resolved -Force
    }
}
[Console]::WriteLine($output)

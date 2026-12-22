#requires -Version 7.2
param([string]$Adapter,[switch]$PrepareOnly)
$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
if(!(Test-Path -LiteralPath Host/portable)){throw 'Run the extracted Windows server package.'}
foreach($name in 'private','Data'){
    $dir=[IO.DirectoryInfo]::new("$PWD/$name")
    if(!$dir.Exists){
        $acl=[Security.AccessControl.DirectorySecurity]::new()
        $acl.SetAccessRuleProtection($true,$false)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.WindowsIdentity]::GetCurrent().User,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
        [IO.FileSystemAclExtensions]::Create($dir,$acl)
    }
    $dir.Refresh()
    if(($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or ![IO.FileSystemAclExtensions]::GetAccessControl($dir).AreAccessRulesProtected){throw "Use a private NTFS directory for $name."}
}
if(!(Test-Path private/owner.key)){[IO.File]::WriteAllBytes("$PWD/private/owner.key",[Security.Cryptography.RandomNumberGenerator]::GetBytes(32))}
$rsa=[Security.Cryptography.RSA]::Create(3072)
try {
    if(Test-Path private/publisher.pk8){
        $read=0
        $rsa.ImportPkcs8PrivateKey([IO.File]::ReadAllBytes("$PWD/private/publisher.pk8"),[ref]$read)
    }else{
        if((Test-Path publisher.der) -or (Test-Path Data/state)){throw 'Restore your original private directory to preserve trust.'}
        [IO.File]::WriteAllBytes("$PWD/private/publisher.pk8",$rsa.ExportPkcs8PrivateKey())
    }
    [IO.File]::WriteAllBytes("$PWD/publisher.der",$rsa.ExportSubjectPublicKeyInfo())
}finally{$rsa.Dispose()}
foreach($app in 'codex','claude','blender'){
    $exe=(Get-Command "$app.exe" -CommandType Application -ErrorAction SilentlyContinue|Select-Object -First 1).Source
    if($app -eq 'blender'){
        if($env:MODLAB_BLENDER){$exe=$env:MODLAB_BLENDER}
        if(!$exe){$exe=Get-ChildItem "$env:ProgramFiles/Blender Foundation/Blender 5*/blender.exe" -ErrorAction SilentlyContinue|Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName}
    }
    $config=if($app -eq 'codex'){'cli'}else{$app}
    if($exe){[IO.File]::WriteAllText("$PWD/Host/author/$config.txt",$exe)}
    elseif(Test-Path -LiteralPath "$PWD/Host/author/$config.txt"){[IO.File]::Delete("$PWD/Host/author/$config.txt")}
}
if(!$PrepareOnly -and !(Test-Path Host/author/cli.txt) -and !(Test-Path Host/author/claude.txt) -and !$env:OPENAI_API_KEY -and !$env:ANTHROPIC_API_KEY -and !(Test-Path private/openai.dpapi) -and !(Test-Path private/anthropic.dpapi)){
    throw 'Install and sign into Codex or Claude CLI, or configure OPENAI_API_KEY or ANTHROPIC_API_KEY on the host.'
}
if(Test-Path Host/author/blender.txt){
    if(!(Test-Path Host/author/modules.zip)){
        Write-Host 'Preparing pinned Blender libraries. Git for Windows and internet access are needed once.'
        & "$PSScriptRoot/Stage-ModelLibraries.ps1" -Author "$PWD/Host/author"
    }
}else{Write-Warning 'Modeling requires Blender 5.3. Install it and restart, or set MODLAB_BLENDER to blender.exe.'}
if($PrepareOnly){return}
if(!$Adapter){$Adapter=Read-Host 'Press Enter for this PC, or type a private LAN or VPN adapter name'}
if(!$Adapter){$Adapter='loopback-test'}
Set-Location Host
& ../runtime/dotnet.exe ./ModHost.dll --share $Adapter
exit $LASTEXITCODE

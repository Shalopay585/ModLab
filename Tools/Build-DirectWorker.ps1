param([string]$Release,[switch]$Aurora,[switch]$Delta,[switch]$Prism,[switch]$Surge,[switch]$Tide,[switch]$Nova,[switch]$Studio,[switch]$Sky,[switch]$Art,[switch]$Scenes)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    if($Release -and (!$Aurora -or $Release -notmatch '^\d{1,4}\.\d{1,4}\.\d{1,4}$')){throw 'Invalid release'}
    $out=if($Release){(Resolve-Path "artifacts/App-$Release").Path}elseif($Aurora){(Resolve-Path artifacts/Aurora).Path}elseif($Delta){(Resolve-Path artifacts/Delta).Path}elseif($Prism){(Resolve-Path artifacts/Prism).Path}elseif($Surge){(Resolve-Path artifacts/Surge).Path}elseif($Tide){(Resolve-Path artifacts/Tide).Path}elseif($Nova){(Resolve-Path artifacts/Nova).Path}elseif($Studio){(Resolve-Path artifacts/Studio).Path}elseif($Sky){(Resolve-Path artifacts/Sky).Path}elseif($Art){(Resolve-Path artifacts/Art).Path}elseif($Scenes){(Resolve-Path artifacts/Scenes).Path}else{(Resolve-Path artifacts/Direct).Path}
    $hostDir="$out/Host"
    $version=((Get-Content ModLab/ProjectSettings/ProjectVersion.txt)[0] -split ' ')[1]
    $unity="C:/Program Files/Unity/Hub/Editor/$version/Editor/Data"
    & ./Tools/Build-Guards.ps1 -HostDir $hostDir -Studio:$Studio -Prism:$Prism
    $worker="$hostDir/compiler"
    # Never reuse a developer build with embedded local PDB paths. Keep numbered
    # release intermediates in disposable staging, outside the signed worker.
    $compilerOptions=@()
    if($Release){$compilerOptions+="-p:IntermediateOutputPath=$out/GPU/CompilerObj/"}
    dotnet publish Compiler -c Release --no-self-contained -o $worker "-p:UnityData=$unity" -p:NuGetAudit=false -p:DebugType=None @compilerOptions --nologo
    if($LASTEXITCODE){throw 'Compiler failed'}
    if($Aurora) {
        Copy-Item "$out/GPU/RTXPT_Intro.hlsli","$out/GPU/NVIDIA-*-LICENSE.txt" -Destination $worker -Force
        & "$PSScriptRoot/Stage-RTXPT.ps1" -Output $worker -Compiler
    }
    $dotnet=Split-Path (Get-Command dotnet.exe).Source
    $runtime=Get-ChildItem "$dotnet/shared/Microsoft.NETCore.App" -Directory | Where-Object Name -Like '10.0.*' | Sort-Object {[version]$_.Name} -Descending | Select-Object -First 1 -ExpandProperty Name
    foreach($piece in 'host/fxr','shared/Microsoft.NETCore.App') {
        $d=New-Item -ItemType Directory -Force "$worker/runtime/$piece"
        if(!(Test-Path "$d/$runtime")) {Copy-Item "$dotnet/$piece/$runtime" $d.FullName -Recurse}
    }
    $source=Get-Content "$out/player.txt"
    $refs=New-Item -ItemType Directory -Force "$worker/refs"
    $managed="$source/ModLab_Data/Managed"
    if(Get-ChildItem $refs -File | Where-Object {!(Test-Path "$managed/$($_.Name)")}){throw 'Stale worker references'}
    Copy-Item "$managed/*.dll" $refs.FullName -Force
    $routes=Get-Content "$out/routes.txt"
    Copy-Item "$routes/GameHooks.cs",ModLab/Assets/ModLab/GameMod.cs,ModLab/Assets/ModLab/Spellbook.cs,ModLab/Assets/ModLab/LabPlayer.cs "$hostDir/author" -Force
    if(!(Test-Path "$out/private/owner.key")) {
        $acl=[Security.AccessControl.DirectorySecurity]::new()
        $acl.SetAccessRuleProtection($true,$false)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.WindowsIdentity]::GetCurrent().User,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
        $private=[IO.DirectoryInfo]::new("$out/private")
        if(!$private.Exists){[IO.FileSystemAclExtensions]::Create($private,$acl)}
        $private.Refresh()
        if(!([IO.FileSystemAclExtensions]::GetAccessControl($private)).AreAccessRulesProtected -or ($private.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Missing private key directory protections'}
        $key="$private/owner.key"
        [IO.File]::WriteAllBytes($key,[Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    }
    $keyPath="$out/private/publisher.pk8"
    $priorKey=if($Release){'artifacts/Aurora/private/publisher.pk8'}elseif($Aurora){'artifacts/Delta/private/publisher.pk8'}elseif($Delta){'artifacts/Prism/private/publisher.pk8'}elseif($Prism){'artifacts/Surge/private/publisher.pk8'}elseif($Surge){'artifacts/Tide/private/publisher.pk8'}elseif($Tide){'artifacts/Nova/private/publisher.pk8'}else{'artifacts/Studio/private/publisher.pk8'}
    if($Release -and !(Test-Path $priorKey)){
        if(Test-Path 'artifacts/app.json'){
            $current=(Get-Content artifacts/app.json -Raw|ConvertFrom-Json).current
            if($current -notmatch '^\d+\.\d+\.\d+$'){throw 'Restore the previous publisher key.'}
            $priorKey="artifacts/App-$current/private/publisher.pk8"
            if(!(Test-Path $priorKey)){throw 'Restore the previous publisher key.'}
        }elseif(Test-Path 'artifacts/Aurora/publisher.der'){throw 'Restore the Aurora publisher key.'}
    }
    if(($Prism -or $Surge -or $Nova -or $Tide) -and !(Test-Path $keyPath) -and (Test-Path $priorKey)){
        if(!([IO.FileSystemAclExtensions]::GetAccessControl([IO.DirectoryInfo]::new("$out/private"))).AreAccessRulesProtected){throw 'Unprotected key folder'}
        Copy-Item -LiteralPath $priorKey -Destination $keyPath
    }
    $signer=[Security.Cryptography.RSA]::Create(3072)
    try {
        if(Test-Path -LiteralPath $keyPath) {
            $read=0
            $signer.ImportPkcs8PrivateKey([IO.File]::ReadAllBytes($keyPath),[ref]$read)
        } else {
            [IO.File]::WriteAllBytes($keyPath,$signer.ExportPkcs8PrivateKey())
        }
        [IO.File]::WriteAllBytes("$out/publisher.der",$signer.ExportSubjectPublicKeyInfo())
    } finally {$signer.Dispose()}
} finally {Pop-Location}

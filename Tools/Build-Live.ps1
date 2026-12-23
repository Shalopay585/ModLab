param([string]$Release,[switch]$Direct,[switch]$Aurora,[switch]$Delta,[switch]$Prism,[switch]$Surge,[switch]$Tide,[switch]$Nova,[switch]$Studio,[switch]$Sky,[switch]$Art,[switch]$Scenes,[switch]$ManagerOnly,[switch]$StageOnly,[switch]$Prepared,[switch]$UnityOnly,[switch]$PlayerOnly,[switch]$Both,[switch]$SideBySide)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    if($SideBySide -and (!$Direct -or !$ManagerOnly)){throw 'Use -Direct -ManagerOnly with -SideBySide'}
    . "$PSScriptRoot/LiveProfile.ps1"
    $out=(New-Item -ItemType Directory -Force -Path "artifacts/$mode").FullName
    if(!$ManagerOnly -and !$StageOnly) {
        if(!$Prepared){ & ./Tools/Prepare-Live.ps1 -Release $Release -Direct:$Direct -Scenes:$Scenes -Art:$Art -Sky:$Sky -Studio:$Studio -Nova:$Nova -Tide:$Tide -Surge:$Surge -Aurora:$Aurora -Delta:$Delta -Prism:$Prism }
        # Unity package imports still hit MAX_PATH in nested checkouts.
        $folder=if($Aurora){"A-$([guid]::NewGuid().ToString('N').Substring(0,8))"}else{"$mode-build-$([guid]::NewGuid())"}
        $work=(New-Item -ItemType Directory -Path "artifacts/$folder").FullName
        $project=(New-Item -ItemType Directory -Path "$work/Game").FullName
        foreach($item in 'Assets','Packages','ProjectSettings') {
            $path="ModLab/$item"
            if(Get-ChildItem $path -Recurse -Force -Attributes ReparsePoint){throw 'Linked project input'}
            Copy-Item $path $project -Recurse
        }
        & ./Tools/Build-Traversal.ps1 $project
        $routes=Get-Content "$out/routes.txt"
        Copy-Item "$routes/*.cs" "$project/Assets/Gameplay" -Force
        Copy-Item "$out/version.txt" "$project/Assets/ModLab/Resources/BuildVersion.txt"
        $audio="$project/ProjectSettings/AudioManager.asset"
        if(!$Direct) { [IO.File]::WriteAllText($audio,[IO.File]::ReadAllText($audio).Replace('m_DisableAudio: 0','m_DisableAudio: 1')) }
        $env:MODLAB_BAKE=if($Sky){'1'}else{'0'}
        if($Sky) {
            unity run $project --timeout 600 --no-tail --log-file "$work/bake.log" -- -buildTarget Win64 -executeMethod ModLab.Editor.SourceLighting.Bake
            if($LASTEXITCODE -or !(Select-String -LiteralPath "$work/bake.log" -SimpleMatch MODLAB_BAKE_READY -Quiet)){throw "Bake failed. See $work/bake.log"}
        }
        $env:MODLAB_PRISM=if($Prism){'1'}else{'0'}
        $env:MODLAB_CATALOG="$work/level.txt"
        $env:MODLAB_PLAYER="$work/Player"
        "Packaging $work"
        # Cold URP shader caches can take over 40 minutes on build machines.
        unity run $project --timeout 10800 --no-tail --log-file "$work/build.log" -- -buildTarget Win64 -executeMethod ModLab.Editor.LiveBuild.Package
        if ($LASTEXITCODE -or !(Select-String -LiteralPath "$work/build.log" -SimpleMatch MODLAB_LIVE_READY -Quiet)) {
            throw "Unity packaging failed. See $work/build.log"
        }
        Copy-Item "$work/level.txt" "$out/Level.txt" -Force
        Copy-Item "$work/level.txt" "$out/Host/author/Level.txt" -Force
        [IO.File]::WriteAllText("$out/player.txt","$work/Player")
    }
    if($UnityOnly){return}
    if(!$ManagerOnly) {
        if($Direct) { & ./Tools/Build-Materials.ps1 -Output "$out/GPU" -Prism:$Prism -RTXPT:$Aurora }
        if(!$StageOnly -or !(Test-Path "$out/ModLabGuard.dll")) { & ./Tools/Build-Sandbox.ps1 -Release $Release -Supervisor -Live -Direct:$Direct -Scenes:$Scenes -Art:$Art -Sky:$Sky -Studio:$Studio -Nova:$Nova -Tide:$Tide -Surge:$Surge -Aurora:$Aurora -Delta:$Delta -Prism:$Prism }
        $source=Get-Content "$out/player.txt"
        $assembly=[IO.File]::ReadAllBytes("$source/ModLab_Data/Managed/Assembly-CSharp.dll")
        $strings=[Text.Encoding]::Unicode.GetString($assembly)+[Text.Encoding]::Unicode.GetString($assembly,1,$assembly.Length-1)
        if(!$strings.Contains('Live supervised playground ready.') -or !$strings.Contains('MODLAB_SCRATCH')) {throw 'Incorrect player'}
        if(!$Nova) {
            $request=@{target='CameraMotion.FieldOfView';body='{ return sprint ? 105f : 98f; }';fields='';helpers=''} | ConvertTo-Json -Compress
            $answer=$request | & "$out/Host/ModHost.exe" --compile | ConvertFrom-Json
            if(!$answer.Candidate) {throw $answer.Error}
            [IO.File]::WriteAllText("$out/WideView.txt",$answer.Candidate.Payload)
        }
    }
    if($PlayerOnly){return}
    if($Direct -and !$ManagerOnly){ & ./Tools/Build-DirectWorker.ps1 -Release $Release -Scenes:$Scenes -Art:$Art -Sky:$Sky -Studio:$Studio -Nova:$Nova -Tide:$Tide -Surge:$Surge -Aurora:$Aurora -Delta:$Delta -Prism:$Prism }
    $suffix=if($SideBySide){'-Parallel'}else{''}
    $variants=if ($Both){'Local','Client'}else{'Local'}
    foreach($variant in $variants) {
        $dest=(New-Item -ItemType Directory -Force -Path "$out/$variant$suffix").FullName
        if($SideBySide) {
            # Use only the clean client distribution. Never copy a live supervisor's session folders.
            foreach($piece in 'ModLab','ModLabGuard.dll','ModLabSandbox.exe','runtime') {
                Copy-Item -LiteralPath "$out/Client/$piece" -Destination $dest -Recurse -Force
            }
        }
        if(!$ManagerOnly) {
            if($Direct) {
                $plugins=New-Item -ItemType Directory -Force "$source/ModLab_Data/Plugins/x86_64"
                Copy-Item "$out/GPU/ModLabMaterials.dll" $plugins.FullName -Force
                if($Aurora) {
                    Copy-Item "$out/Host/compiler/NVIDIA-*-LICENSE.txt" -Destination $dest -Force
                }
                if($Prism) {
                    foreach($file in 'ModLabReconstruction.exe','nvngx_dlss.dll','nvngx_dlssd.dll','NVIDIA-DLSS-LICENSE.txt') {
                        Copy-Item -LiteralPath "$out/GPU/$file" -Destination $dest -Force
                        if($variant -eq 'Local'){Copy-Item -LiteralPath "$out/GPU/$file" -Destination "$out/Host" -Force}
                    }
                }
            }
            $game=(New-Item -ItemType Directory -Force -Path "$dest/ModLab").FullName
            if((Get-Item $game).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked game'}
            foreach($item in 'dstorage.dll','dstoragecore.dll','ModLab.exe','ModLab_Data','MonoBleedingEdge','D3D12','UnityPlayer.dll') {
                Copy-Item -LiteralPath "$source/$item" -Destination $game -Recurse -Force
            }
            foreach($file in Get-ChildItem $game -File -Recurse -Force) {
                $relative=[IO.Path]::GetRelativePath($game,$file.FullName)
                if($file.Name -match 'UnityCrashHandler|ModHost|ModLabRunner|local-host|\.device$|\.pfx$' -or
                    (Get-FileHash $file.FullName).Hash -ne (Get-FileHash "$source/$relative").Hash) {throw "Unexpected staged file $relative"}
            }
            Copy-Item "$out/ModLabGuard.dll","$out/ModLabSandbox.exe" $dest -Force
        }
        if($Studio -and !$ManagerOnly -and $variant -eq 'Local') {
            $preview=New-Item -ItemType Directory -Force "$out/Host/preview"
            if($preview.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked preview'}
            foreach($item in Get-ChildItem $game -Force) {Copy-Item -LiteralPath $item.FullName -Destination $preview.FullName -Recurse -Force}
            & "$PSScriptRoot/Build-Study.ps1" -Output $out -Prism ([bool]$Prism)
        }
        dotnet publish Manager "-p:DirectBuild=$([bool]$Direct)" "-p:LabBuild=$labProfile" "-p:LabFolder=$mode" "-p:ModLabRelease=$Release" -c Release --no-self-contained -p:AppHostRelativeDotNet=runtime -p:AppHostDotNetSearch=AppRelative -o $dest "-p:LocalHostLaunch=$($variant -eq 'Local')" -p:NuGetAudit=false -p:DebugType=None --nologo
        if($LASTEXITCODE){throw 'Manager failed'}
        if(!(Test-Path "$dest/runtime/host/fxr")) {
            $dotnet=Split-Path (Get-Command dotnet.exe).Source
            $runtime=Get-ChildItem "$dotnet/shared/Microsoft.WindowsDesktop.App" -Directory | Where-Object Name -Like '10.0.*' | Sort-Object {[version]$_.Name} -Descending | Select-Object -First 1 -ExpandProperty Name
            foreach($piece in 'host/fxr','shared/Microsoft.NETCore.App','shared/Microsoft.WindowsDesktop.App') {
                $d=New-Item -ItemType Directory -Force "$dest/runtime/$piece"
                Copy-Item "$dotnet/$piece/$runtime" $d.FullName -Recurse
            }
            Copy-Item "$dotnet/LICENSE.txt","$dotnet/ThirdPartyNotices.txt" "$dest/runtime" -Force
        }
        "Ready $dest/ModLabManager.exe"
    }
} finally { Pop-Location }

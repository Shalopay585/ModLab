param([string]$Output = 'artifacts/M4.1')
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    $out = [IO.Path]::GetFullPath((Join-Path $PWD $Output))
    # Refuse a live target before touching the worker export, runner or host binaries.
    # Scenes uses the prior Direct history lock, so also check this exact host binary.
    if(Get-Process -Name ModHost -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$out\Host\ModHost.exe" }) {
        throw 'This host is running. Stop it before republishing this build.'
    }
    if(Test-Path "$out/Host/state/running.lock") {
        try { [IO.File]::Open("$out/Host/state/running.lock",'Open','Read','None').Dispose() }
        catch {throw 'This host is running. Stop it before republishing this build.'}
    }
    if($Output -in 'artifacts/Direct','artifacts/Tide','artifacts/Surge' -and (Test-Path "$out/pending-policy/Install.ps1")) {
        & "$out/pending-policy/Install.ps1" -Install
    }
    New-Item -ItemType Directory -Force "$out/Host/fixture","$out/Runner","$out/logs" | Out-Null
    Copy-Item -LiteralPath Sandbox/Guest.ps1 -Destination "$out/Host" -Force
    Copy-Item -LiteralPath Tools/Start-Friend-Host.cmd -Destination $out -Force
    $author=New-Item -ItemType Directory -Force "$out/Host/author"
    $game=New-Item -ItemType Directory -Force "$author/game"
    $refs=New-Item -ItemType Directory -Force "$author/refs"
    $version=((Get-Content ModLab/ProjectSettings/ProjectVersion.txt)[0] -split ' ')[1]
    $unity="C:/Program Files/Unity/Hub/Editor/$version/Editor/Data"
    Copy-Item -LiteralPath "$unity/NetStandard/ref/2.1.0/netstandard.dll","$unity/Managed/UnityEngine/UnityEngine.CoreModule.dll","$unity/Managed/UnityEngine/UnityEngine.InputLegacyModule.dll" -Destination $refs -Force
    $snapshot=@('ModAI/Worker.md','ModAI/Gameplay.md','ModAI/Gameplay.schema.json','ModAI/Screen.schema.json','ModAI/Review.schema.json',
        'ModAI/Direction.schema.json','ModAI/BriefText.schema.json','ModAI/Research.schema.json',
        'ModLab/Docs/README.md','ModLab/Docs/Runtime.md','ModLab/Docs/PlayerModules.md')
    $gameFiles=@(Get-ChildItem ModLab/Assets/Gameplay -File -Filter '*.cs' | ForEach-Object {"ModLab/Assets/Gameplay/$($_.Name)"})
    $snapshot+=$gameFiles
    if(Get-ChildItem $game -File -Filter '*.cs' | Where-Object {"ModLab/Assets/Gameplay/$($_.Name)" -notin $gameFiles}) {throw 'Stale export. Archive the old author/game folder first.'}
    foreach ($path in $snapshot) {
        $source=Get-Item -LiteralPath $path
        while ($source.FullName -ne $PWD.Path) {
            if ($source.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked input $path" }
            $source=Get-Item -LiteralPath (Split-Path -Parent $source.FullName)
        }
        if (Select-String -LiteralPath $path -Pattern 'sk-[a-z0-9_-]{24,}|BEGIN .*PRIVATE KEY|(?:password|api_key|token)\s*[:=]\s*["'']\w{8,}' -Quiet) {throw "Review export $path"}
        $dest=if ($path -in $gameFiles) {$game} else {$author}
        Copy-Item -LiteralPath $path -Destination $dest -Force
    }
    if(Test-Path "$out/Level.txt") {Copy-Item "$out/Level.txt" $author -Force}
    if(Test-Path "$out/version.txt") {Copy-Item "$out/version.txt" $author -Force}
    foreach($entry in 'codex','claude'){
        $command=Get-Command "$entry.exe" -CommandType Application -ErrorAction SilentlyContinue|Select-Object -First 1
        $file=if($entry -eq 'codex'){'cli'}else{'claude'}
        [IO.File]::WriteAllText("$author/$file.txt",[string]$command.Source)
    }
    # Compile against the Windows inbox .NET Framework. No runtime download on the client.
    & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /optimize+ /target:exe "/out:$out\Runner\ModLabRunner.exe" Runner\Program.cs
    if ($LASTEXITCODE) {throw 'Runner compilation failed'}
    Copy-Item -LiteralPath Fixtures/Strafe/strafe.logic -Destination "$out/Host/fixture/strafe.logic"
    $labProfile=$Output
    $release=''
    if($Output -match '^artifacts/App-(\d+\.\d+\.\d+)$'){
        $release=$Matches[1]
        $labProfile='artifacts/Aurora'
    }
    $scenes=$labProfile -in 'artifacts/Scenes','artifacts/Art','artifacts/Sky','artifacts/Studio','artifacts/Nova','artifacts/Tide','artifacts/Surge','artifacts/Prism','artifacts/Delta','artifacts/Aurora'
    $direct=$scenes -or $Output -eq 'artifacts/Direct'
    if($direct) {Copy-Item ModAI/BakedLighting.cs,ModAI/Direct.md,ModAI/Direct.schema.json,ModAI/Edit.schema.json,ModAI/Quick.schema.json,ModAI/DirectReview.schema.json,ModAI/Visual.schema.json $author -Force}
    if($direct) { & "$PSScriptRoot/Prepare-Models.ps1" -Author $author }
    if($direct -and $labProfile -ne 'artifacts/Aurora') {
        foreach($entry in 'Direct.md','Runtime.md'){
            $guide=Get-Content -LiteralPath "$author/$entry" -Raw
            $guide=$guide -replace '(?ms)^### Aurora RTXPT.*?(?=^### )','' -replace '(?m)^- Aurora RTXPT.*\r?\n',''
            [IO.File]::WriteAllText("$author/$entry",$guide)
        }
    }
    if($direct -and $labProfile -notin 'artifacts/Delta','artifacts/Aurora') {
        foreach($entry in 'Direct.md','Runtime.md'){
            $guide=Get-Content -LiteralPath "$author/$entry" -Raw
            $guide=$guide -replace '(?ms)^### Delta GPU1.*?(?=^### )','' -replace '(?m)^- Delta GPU1.*\r?\n',''
            [IO.File]::WriteAllText("$author/$entry",$guide)
        }
    }
    if($direct -and $labProfile -notin 'artifacts/Prism','artifacts/Delta','artifacts/Aurora') {
        $guide=Get-Content -LiteralPath "$author/Direct.md" -Raw
        [IO.File]::WriteAllText("$author/Direct.md",($guide -replace '(?ms)^- Prism adds NVIDIA DLSS.*?(?=^- Surge GPU streams)',''))
        $gameGuide=Get-Content -LiteralPath "$author/Runtime.md" -Raw
        [IO.File]::WriteAllText("$author/Runtime.md",($gameGuide -replace '(?ms)^### Prism reconstruction.*?(?=^### )',''))
    }
    dotnet publish Server/ModHost.csproj "-p:ModLabRelease=$release" "-p:DirectBuild=$direct" "-p:ScenesBuild=$scenes" -c Release -o "$out/Host" --nologo -p:NuGetAudit=false -p:DebugType=None -p:UseSharedCompilation=false "-p:UnityData=$unity"
    if ($LASTEXITCODE) {throw 'Host compilation failed'}
} finally {Pop-Location}

# Build the batch-only camera driver against the same Unity modules and woven
# gameplay sources as the signed game. It is never copied into the live player.
param([Parameter(Mandatory)][string]$Output,[bool]$Prism=$true)
$ErrorActionPreference='Stop'
$dest=New-Item -ItemType Directory -Force "$Output/Host/study"
$work=New-Item -ItemType Directory -Force "$Output/study-build"
$null=New-Item -ItemType Directory -Force "$work/ProjectSettings","$work/Assets/ModLab/Resources"
Copy-Item -LiteralPath ModLab/ProjectSettings/ProjectVersion.txt -Destination "$work/ProjectSettings" -Force
& "$PSScriptRoot/Build-Traversal.ps1" $work.FullName
$csc=Join-Path (Split-Path (Get-Command dotnet.exe).Source) "sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
$refs=Get-ChildItem "$Output/Host/preview/ModLab_Data/Managed" -Filter '*.dll' -File |
    Where-Object Name -NotLike 'Assembly-CSharp*' | ForEach-Object {"/reference:"+$_.FullName}
$routes=[IO.File]::ReadAllText("$Output/routes.txt").Trim()
$src=Get-ChildItem ModLab/Assets/ModLab,$routes,ModLab/Assets/TutorialInfo/Scripts -Filter '*.cs' -File |
    Where-Object Name -NE 'Preview.cs' | ForEach-Object FullName
$symbols=if($Prism){'MODLAB_DIRECT,MODLAB_LIVE,MODLAB_PRISM'}else{'MODLAB_DIRECT,MODLAB_LIVE'}
dotnet $csc /nologo /target:library /nostdlib /deterministic /optimize+ /langversion:9 /unsafe- /nowarn:0649,0618,1998 `
    "/define:$symbols,UNITY_STANDALONE_WIN,UNITY_5_3_OR_NEWER" `
    "/out:$dest/Assembly-CSharp.dll" @refs @src "$work/Assets/ModLab/FixturePin.cs" "$PSScriptRoot/PreviewStudy.cs"
if($LASTEXITCODE){throw 'Preview driver compilation failed.'}

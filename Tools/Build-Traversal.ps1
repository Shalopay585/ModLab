param([Parameter(Mandatory)][string]$Project)
$ErrorActionPreference='Stop'
$version=((Get-Content "$Project/ProjectSettings/ProjectVersion.txt")[0] -split ' ')[1]
$data="C:/Program Files/Unity/Hub/Editor/$version/Editor/Data"
$csc=Join-Path (Split-Path (Get-Command dotnet.exe).Source) "sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
$refs=@("/reference:$data/NetStandard/ref/2.1.0/netstandard.dll")
foreach($module in 'CoreModule','PhysicsModule') {
    $refs+="/reference:$data/Managed/UnityEngine/UnityEngine.$module.dll"
}
$output="$Project/Assets/ModLab/Resources/Traversal.bytes"
dotnet $csc /nologo /target:library /nostdlib /deterministic /optimize+ "/out:$output" @refs Fixtures/Traversal/WallRide.cs
if ($LASTEXITCODE) {throw 'Trusted fixture compilation failed'}
$hash=(Get-FileHash $output).Hash
[IO.File]::WriteAllText("$Project/Assets/ModLab/FixturePin.cs","namespace ModLab { internal static class FixturePin { internal const string Digest=""$hash""; } }")

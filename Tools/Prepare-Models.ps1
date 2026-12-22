param([Parameter(Mandatory)][string]$Author)
$ErrorActionPreference='Stop'
Copy-Item -LiteralPath ModAI/Model.md,ModAI/Model.schema.json,ModAI/Studio.py,ModAI/Artist.py,ModAI/Forge.py,ModAI/ModelEdit.schema.json -Destination $Author -Force
& "$PSScriptRoot/Stage-ModelLibraries.ps1" -Author $Author
& "$PSScriptRoot/Build-Guards.ps1" -HostDir (Split-Path $Author) -ModelOnly
$exe = Get-Command blender.exe -ErrorAction SilentlyContinue -CommandType Application | Select-Object -First 1 -ExpandProperty Source
if (!$exe) {
    $exe = "${env:ProgramFiles(x86)}/Steam/steamapps/common/Blender/blender.exe"
}
if ($env:MODLAB_BLENDER) { $exe = $env:MODLAB_BLENDER }
if (Test-Path -LiteralPath $exe -PathType Leaf) {
    [IO.File]::WriteAllText("$Author/blender.txt",(Resolve-Path -LiteralPath $exe).Path)
} else { Write-Warning 'No Blender executable. Model requests will fail until Host/author/blender.txt is configured.' }

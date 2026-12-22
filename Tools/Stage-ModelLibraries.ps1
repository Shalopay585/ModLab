# Host only. Archive tracked inputs directly from immutable commits. No pip, site packages or runtime downloads.
param([Parameter(Mandatory)][string]$Author)
$ErrorActionPreference='Stop'
$cache=New-Item -ItemType Directory -Force "$PSScriptRoot/../artifacts/ForgeLibs"
$stage=New-Item -ItemType Directory -Path (Join-Path $cache ([guid]::NewGuid().ToString('N')))
$inputs=New-Item -ItemType Directory "$stage/packages"
function Export-ModelSource($repo,$revision,$paths) {
    $name=($repo -split '/')[-1]
    $tree=Join-Path $cache $name
    if(!(Test-Path "$tree/.git")) {
        git init --quiet $tree
        if($LASTEXITCODE){throw "Could not initialize $name cache."}
    }
    git -C $tree cat-file -e "$revision^{commit}" 2>$null
    if($LASTEXITCODE){
        git -C $tree fetch --depth=1 "https://github.com/$repo.git" $revision
        if($LASTEXITCODE){throw "Could not fetch $repo at $revision."}
    }
    git -C $tree archive --format=tar "--output=$stage/source.tar" $revision -- $paths
    if($LASTEXITCODE){throw "Missing pinned source for $repo."}
    tar -xf "$stage/source.tar" -C $inputs
    if($LASTEXITCODE){throw "Could not extract $repo."}
}
try {
    Export-ModelSource 'shakystar/mesh-workbench' 'f9fc2d7f149ef77ad73dee59b4686ee76705b7f3' @('src/mesh_workbench','LICENSE','THIRD_PARTY_NOTICES.md')
    Move-Item -LiteralPath "$inputs/src/mesh_workbench" -Destination $inputs
    Export-ModelSource 'mikedh/trimesh' '87548dfe8c31cc4d084ebb75873c43290f2bddf4' @('trimesh','LICENSE.md')
    Export-ModelSource 'Fleynaro/blender-cad' 'd0739f913749683641357bcfcf3d9794fa4224b1' @('blender_cad')
    # Blender includes NumPy but not SciPy. Defer the optional numerical solver dependency.
    $solver="$inputs/blender_cad/solver.py"
    $source=[IO.File]::ReadAllText($solver).Replace('from scipy.optimize import brute, differential_evolution, minimize, shgo','')
    foreach($fn in 'minimize','brute','shgo','differential_evolution'){
        $source=$source -replace "(?m)^( +)(.*= $fn\()",('$1from scipy.optimize import '+$fn+"`n"+'$1$2')
    }
    [IO.File]::WriteAllText($solver,$source)
    [IO.Compression.ZipFile]::CreateFromDirectory($inputs.FullName,"$stage/modules.zip")
    Copy-Item -LiteralPath "$stage/modules.zip" -Destination "$Author/modules.zip" -Force
} finally {
    if($stage.Parent.FullName -eq $cache.FullName -and $stage.Name -match '^[0-9a-f]{32}$'){
        Remove-Item -LiteralPath $stage.FullName -Recurse -Force
    }
}

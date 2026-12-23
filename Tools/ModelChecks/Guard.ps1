# Exercise only fixed test inputs. Never read a generated script, job or credential.
param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference='Stop'
if($Folder -cnotmatch '^artifacts/(ModelSmoke[A-Za-z0-9-]*|App-\d+\.\d+\.\d+)$'){throw 'Expected an isolated check or numbered release.'}
$service=(Resolve-Path "$Folder/Host").Path
$blender=[IO.File]::ReadAllText("$service/author/blender.txt").Trim()
function Invoke-ArtistProbe([string]$Script,[int]$Expected,[switch]$Cancel,[switch]$ShapeOnly,[switch]$Serial,[switch]$NativeOnly) {
    $info=[Diagnostics.ProcessStartInfo]::new("$service/ModelGuard.exe")
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.RedirectStandardInput=$info.RedirectStandardOutput=$info.RedirectStandardError=$true
    $info.ArgumentList.Add($blender)
    $info.ArgumentList.Add('256')
    if($Serial){$info.ArgumentList.Add('--serial')}
    if($NativeOnly){$info.ArgumentList.Add('--native')}
    $info.Environment['MODLAB_PROBE']='must stay in guard'
    $proc=[Diagnostics.Process]::Start($info)
    $buf=[IO.MemoryStream]::new()
    try {
        $copy=$proc.StandardOutput.BaseStream.CopyToAsync($buf)
        $errors=$proc.StandardError.ReadToEndAsync()
        $proc.StandardInput.WriteLine((@{python=$Script;focus=@();shapeOnly=[bool]$ShapeOnly}|ConvertTo-Json -Compress))
        if($Cancel){Start-Sleep -Milliseconds 1500; $proc.StandardInput.Close()}
        if(!$proc.WaitForExit(60000)){throw 'Guard did not finish'}
        $copy.GetAwaiter().GetResult() | Out-Null
        if($proc.ExitCode -ne $Expected -or ($Expected -and $buf.Length)){throw "Guard $($proc.ExitCode) $($errors.Result)"}
        if($Expected -eq 2 -and !$errors.Result.Contains('repair-marker')){throw 'Missing script diagnostic'}
        if($Cancel -and !$errors.Result.Contains('cancelled')){throw 'Cancellation failed'}
        return ,$buf.ToArray()
    }finally{
        if(!$proc.HasExited){$proc.Kill($true)}
        $proc.Dispose()
        $buf.Dispose()
    }
}
# The sentinel is a harmless, already public input outside the disposable container.
$probe=@'
import os
from pathlib import Path
assert 'MODLAB_PROBE' not in os.environ
try:
    Path(SENTINEL).read_bytes()
except PermissionError:
    pass
else:
    raise Exception('Host file visible')
bpy.ops.mesh.primitive_cube_add(size=.1)
o=bpy.context.object
o.name='Pivot'
m=bpy.data.materials.new('Finish')
o.data.materials.append(m)
tree=m.node_tree
noise=tree.nodes.new('ShaderNodeTexNoise')
bump=tree.nodes.new('ShaderNodeBump')
p=tree.nodes['Principled BSDF']
for dest in [p.inputs['Roughness'],p.inputs['Base Color'],bump.inputs['Height']]:
    tree.links.new(noise.outputs[0],dest)
tree.links.new(bump.outputs[0],p.inputs['Normal'])
'@
$probe=$probe.Replace('SENTINEL',("$service\author\Model.md" | ConvertTo-Json -Compress))
$assembly=@'
import Forge, blender_cad, trimesh
from mesh_workbench import geometry
a=Forge.pedestal()
assert len(geometry.signature(a))==64
for material in ('rust','leather','fabric','concrete'):
    assert Forge.finish(material).node_tree
b=Forge.pedestal('Twin')
assert [v.co[:] for v in a.data.vertices]==[v.co[:] for v in b.data.vertices]
b.location.x=.08
b.data.materials[0]=Forge.finish('wood')
metal=Forge.weathered("Patina",(.08,.12,.11),(.43,.18,.07))
plate=Forge.panel("Panel",(.18,.02,.12),(.25,0,.07),metal,.004)
assert len(plate.data.vertices)==8
twin=Forge.variant("Copy",plate,(.25,.08,.07))
assert len(twin.data.vertices)>8
Forge.window("Frame",(.15,.01,.1),(.25,-.015,.07),metal,.007)
Forge.truss("Truss",.16,.04,6,.005,(.25,0,.14),metal)
Forge.fasteners("Rivets",[(.18,-.02,.12),(.31,-.02,.12)],.004,metal)
Forge.fasteners("Bolts",[(.18,-.02,.02),(.31,-.02,.02)],.004,metal,bolts=True)
Forge.pipe("Pipe",(.12,0,.01),(.12,0,.1),.008,metal)
Forge.cable("Cable",[(.12,0,.1),(.12,0,.15),(.17,0,.12)],.003,metal)
Forge.lathe("Turned",[(0,0),(.013,0),(.01,.02),(0,.02)],(.12,0,0),metal)
'@
$sample=Invoke-ArtistProbe $assembly 0
if([Text.Encoding]::ASCII.GetString($sample,0,4) -cne 'MDL1'){throw 'Library integration failed'}
$bytes=Invoke-ArtistProbe $probe 0
$single=Invoke-ArtistProbe $probe 0 -Serial -NativeOnly
if($single.Length -ne $bytes.Length){throw 'Single-thread built-in bake changed the mesh layout'}
if([Text.Encoding]::ASCII.GetString($bytes,0,4) -cne 'MDL1' -or
   [BitConverter]::ToInt32($bytes,8) -ne 256){throw 'Missing baked maps'}
$changes=0
$relief=0
for($i=12;$i -lt 12+256*256*4;$i+=64){
    $base=$bytes[$i]/255.0
    $rough=1-$bytes[$i+524288+3]/255.0
    if($base -gt .1 -and $base -lt .98){
        $changes++
        if([Math]::Abs([Math]::Pow(($base+.055)/1.055,2.4)-$rough) -gt .015){throw 'Misregistered channels'}
    }
    if([Math]::Abs([int]$bytes[$i+262144]-128) -gt 2){$relief++}
}
if($changes -lt 100 -or $relief -lt 100){throw 'Missing procedural detail'}
$parts=Invoke-ArtistProbe @'
bpy.ops.mesh.primitive_cube_add(size=.1)
o=bpy.context.object
o.name='Pivot123456789012345678901234567'
o.data.materials.append(bpy.data.materials.new('Base'))
o.data.materials.append(bpy.data.materials.new('Brass'))
o.data.polygons[1].material_index=1
mod=o.modifiers.new('Edges','BEVEL')
mod.width=.003
mod.segments=3
bpy.ops.mesh.primitive_cylinder_add(vertices=32,radius=.01,depth=.02)
c=bpy.context.object
c.name='Bolt'
c.parent=o
c.location.z=.06
c.data.materials.append(o.data.materials[0])
'@ 0
$reader=[IO.BinaryReader]::new([IO.MemoryStream]::new($parts,$false))
try {
    $reader.BaseStream.Position=4
    if($reader.ReadInt32() -ne 2){throw 'Material split lost'}
    foreach($index in 0,1){
        $size=$reader.ReadInt32()
        $null=$reader.BaseStream.Seek(12*$size*$size,'Current')
    }
    if($reader.ReadInt32() -ne 3){throw 'Part count'}
    foreach($expected in 'Pivot123456789012345678901234567','Pivot1234567890123456789_slot1','Bolt'){
        $name=[Text.Encoding]::ASCII.GetString($reader.ReadBytes($reader.ReadInt32()))
        $parent=$reader.ReadInt32()
        if($name -cne $expected -or $parent -ne $(if($name.Length -eq 32){-1}else{0})){throw 'Part hierarchy'}
        $null=$reader.ReadInt32()
        $null=$reader.ReadSingle()
        $height=$reader.ReadSingle()
        $null=$reader.ReadSingle()
        if($name -eq 'Bolt' -and [Math]::Abs($height-.06) -gt .0001){throw 'Pivot height'}
        $vertices=$reader.ReadInt32()
        $null=$reader.BaseStream.Seek(48*$vertices,'Current')
    }
    if($reader.BaseStream.Position -ne $parts.Length){throw 'Invalid mesh data'}
} finally {$reader.Dispose()}
$organicRecipe=@'
import bpy
import Forge as F
bpy.ops.wm.read_factory_settings(use_empty=True)
mat = F.finish("metal")
rings = [(0,0,0,.12,.1),(0,0,.15,.15,.13),(.025,0,.33,.09,.08)]
torso = F.loft("Torso",rings,mat)
arm = F.loft("Arm",[(.15,0,.08,.03,.03),(.14,0,.21,.06,.05),(.13,0,.29,.045,.04)],mat,(.13,0,.27),parent=torso)
F.sculpt(torso,26)
'@
$organic=Invoke-ArtistProbe $organicRecipe 0
$shape=Invoke-ArtistProbe $organicRecipe 0 -ShapeOnly
if([BitConverter]::ToInt32($shape,8) -ne 64 -or $shape.Length -ge $organic.Length){throw 'Lightweight shape pass failed'}
if($env:MODLAB_CHECK_POSES -eq '1') {
    $view=New-Item -ItemType Directory -Path "$Folder/pose-$([guid]::NewGuid().ToString('N'))"
    foreach($phase in 'shape','material'){
        $current=if($phase -eq 'shape'){$shape}else{$organic}
        [IO.File]::WriteAllBytes("$view/asset.bin",$current)
        $hash=(Get-FileHash "$view/asset.bin").Hash
        $start=[Diagnostics.ProcessStartInfo]::new($blender)
        $start.UseShellExecute=$false
        $start.CreateNoWindow=$true
        $start.WorkingDirectory=$view.FullName
        $start.Environment['BLENDER_USER_RESOURCES']="$view/settings"
        foreach($argument in '-b','--factory-startup','--disable-autoexec','-t','4','--python-exit-code','1','-P',
            "$service/author/Studio.py",'--',$phase,$hash,'1','Arm','Torso:slide:Z:0.05'){
            $start.ArgumentList.Add($argument)
        }
        $studio=[Diagnostics.Process]::Start($start)
        try{
            if(!$studio.WaitForExit(150000)){$studio.Kill($true);throw "Studio $phase timeout"}
            if($studio.ExitCode){throw "Studio $phase failed"}
        }finally{$studio.Dispose()}
    }
    foreach($file in 'details.png','profiles.png','surface.png','model.glb','source.blend'){
        if(!(Test-Path "$view/$file")){throw "Missing $file"}
    }
    "Studio poses, materials and GLB round-trip passed."
}
if($organic.Length -lt 64){throw 'Organic helper export failed'}
$null=Invoke-ArtistProbe "raise ValueError('repair-marker')" 2
$null=Invoke-ArtistProbe 'import time; time.sleep(90)' 1 -Cancel
"Blender isolation, aligned sRGB and roughness ($changes samples), normal detail ($relief samples), modifiers, hierarchy, script errors and cancellation passed."

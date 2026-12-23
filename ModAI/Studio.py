"""Rebuild previews exclusively from the broker-verified Unity bytes."""
import sys
import os
import io
import json
import hashlib
import math
import struct
from pathlib import Path
import bpy
import numpy as np
from mathutils import Vector

root = Path.cwd()
small = os.environ.get('MODLAB_SMALL_VIEWS') == '1'


def progress(label):
    print('MODLAB_PREVIEW ' + label, flush=True)


progress("loading mesh")
phase, approved, focus_count, *names = sys.argv[sys.argv.index('--')+1:]
targets, specs = names[:int(focus_count)], names[int(focus_count):]
required = [s.split(':')[0] for s in specs]
content = (root/'asset.bin').read_bytes()
if hashlib.sha256(content).hexdigest().upper()!=approved:
    raise ValueError('Asset changed since validation.')
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.render.resolution_percentage = 100
scene.render.image_settings.file_format = 'PNG'
scene.render.image_settings.color_mode = 'RGB'
scene.render.use_file_extension = True
scene.world = bpy.data.worlds.new("Background")
scene.world.node_tree.nodes['Background'].inputs[0].default_value = (.27,.31,.38,1)
scene.render.engine = 'BLENDER_WORKBENCH'
shade = scene.display.shading
shade.light = 'STUDIO'
shade.color_type = 'SINGLE'
shade.single_color = (.47,.48,.51)
shade.show_cavity = True
shade.cavity_type = 'BOTH'
scene.display.render_aa = 'OFF' if small else '8'
models = {}
total = 0


def check(ok, message):
    if not ok:
        (root/'issue.txt').write_text(message,encoding='utf-8')
        raise ValueError(message)


def material(i,arrays,size):
    mat = bpy.data.materials.new('Surface'+str(i))
    nodes,links = mat.node_tree.nodes,mat.node_tree.links
    p = nodes['Principled BSDF']
    p.location = (320,220)
    nodes['Material Output'].location = (670,220)
    def image(suffix,raw,y):
        img = bpy.data.images.new('M'+str(i)+suffix,size,size,alpha=True)
        values = raw.astype('f')/255
        if suffix!='Color':
            img.colorspace_settings.name = 'Non-Color'
        img.pixels.foreach_set(values.ravel())
        img.pack()
        node = nodes.new('ShaderNodeTexImage')
        node.location = (-580,y)
        node.image = img
        return node.outputs[0]
    links.new(image('Color',arrays[0],500),p.inputs['Base Color'])
    normal = nodes.new('ShaderNodeNormalMap')
    normal.location = (-140,-230)
    links.new(image('Normal',arrays[1],-235),normal.inputs['Color'])
    links.new(normal.outputs[0],p.inputs['Normal'])
    packed = arrays[2].copy()
    packed[:,:,2] = packed[:,:,0]
    packed[:,:,1] = 255-packed[:,:,3]
    packed[:,:,0] = packed[:,:,3] = 255
    split = nodes.new('ShaderNodeSeparateColor')
    split.location = (-140,110)
    links.new(image('MetalRough',packed,124),split.inputs[0])
    links.new(split.outputs[1],p.inputs['Roughness'])
    links.new(split.outputs[2],p.inputs['Metallic'])
    return mat


swatches = []
stream = io.BytesIO(content)


def read(fmt):
    return struct.unpack('<'+fmt,stream.read(struct.calcsize('<'+fmt)))


magic,count = read('4sI')
surfaces = []
for i in range(count):
    size, = read('I')
    arrays = np.frombuffer(stream.read(12*size*size),dtype='u1').reshape(3,size,size,4)
    if phase == 'material':
        surfaces.append(material(i,arrays,size))
        color,normal,packed = arrays.astype('f')/255
        def gray(v):
            return np.repeat(v[:,:,None],3,axis=2)
        preview = np.hstack((color[:,:,:3],gray(1-packed[:,:,3]),gray(packed[:,:,0]),normal[:,:,:3]))
        step = max(1,size//128)
        swatches.append(preview[::step,::step]**2.2)

for i in range(read('I')[0]):
    name = stream.read(read('I')[0]).decode('ascii')
    up,slot,x,z,y,n = read('ii3fI')
    # Reverse Unity winding and its Y/Z swap, preserving split UV and normal seams.
    data = np.frombuffer(stream.read(n*48),dtype='<f4').reshape(-1,3,12)[:,::-1].reshape(n,12)
    mesh = bpy.data.meshes.new(name)
    xyz = data[:,[0,2,1]]
    normals = data[:,[3,5,4]]
    faces = np.cross(xyz[1::3]-xyz[::3],xyz[2::3]-xyz[::3])
    check(np.all((faces*normals.reshape(-1,3,3).sum(1)).sum(1)>0),'Check winding or degenerate triangles on '+name)
    mesh.from_pydata(xyz.tolist(),[],np.arange(n).reshape(-1,3).tolist(),shade_flat=False)
    mesh.uv_layers.new().data.foreach_set('uv',data[:,10:12].ravel())
    mesh.normals_split_custom_set_from_vertices(normals.tolist())
    if surfaces:
        mesh.materials.append(surfaces[slot])
    mesh.update()
    obj = bpy.data.objects.new(name,mesh)
    scene.collection.objects.link(obj)
    if up >= 0:
        obj.parent = list(models.values())[up]
    obj.location = (x,y,z)
    models[name] = obj
    obj.select_set(True)
    total += n//3
check(all(n in models and not models[n].parent for n in required),'Include the required parts as unparented meshes.')
bpy.context.view_layer.update()
progress(f'{len(models)} parts, {total} triangles')
cam = bpy.data.objects.new('Inspection camera',bpy.data.cameras.new('Lens'))
scene.collection.objects.link(cam)
scene.camera = cam
cam.data.type = 'ORTHO'
cam.data.clip_start = .0001
cam.data.clip_end = 5000


def bounds(nodes):
    pts = np.array([tuple(o.matrix_world @ Vector(c)) for o in nodes for c in o.bound_box])
    return Vector((pts.min(0)+pts.max(0))*.5),np.linalg.norm(pts.max(0)-pts.min(0))


center,extent = bounds(models.values())
check(.0001<extent<200,'Check asset dimensions in meters.')
if phase == 'shape':
    points = np.array([tuple(o.matrix_world @ v.co) for o in models.values() for v in o.data.vertices])
    measured = dict(zip(('width','depth','height'),np.ptp(points,axis=0).round(6).tolist()))
    measured['baseZ'] = float(points[:,2].min().round(6))
    (root/'measurements.json').write_text(json.dumps(measured),encoding='utf8')
front = (0,1,0)
angle = (.7,1,.57)
focus = [models[n] for n in targets if n in models][:3] or list(models.values())[:3]


def view(target,direction,width):
    c,e = bounds([target]) if target else (center,extent)
    cam.location = c + Vector(direction).normalized()*extent*2
    cam.rotation_euler = (c-cam.location).to_track_quat('-Z','Y').to_euler()
    cam.data.ortho_scale = max(e*1.05,extent*.07)*width


def sheet(name,shots,cols,pixels,prepare=None):
    if small:
        pixels = pixels * 2 // 3
    rows = math.ceil(len(shots)/cols)
    scene.render.resolution_x = scene.render.resolution_y = pixels
    result = np.zeros((rows*pixels,cols*pixels,4),'f')
    for i,(target,direction) in enumerate(shots):
        progress(f'{name} {i+1}/{len(shots)}')
        if prepare: prepare(i)
        view(target,direction,1)
        path = str(root/'shot.png')
        scene.render.filepath = path
        bpy.ops.render.render(write_still=True)
        img = bpy.data.images.load(path)
        y,x = (rows-1-i//cols)*pixels,i%cols*pixels
        result[y:y+pixels,x:x+pixels] = np.array(img.pixels[:],'f').reshape(pixels,pixels,4)
        bpy.data.images.remove(img)
    img = bpy.data.images.new(name,cols*pixels,rows*pixels,alpha=False)
    img.pixels.foreach_set(result.ravel())
    img.filepath_raw = str(root/(name+'.png'))
    img.file_format = 'PNG'
    img.save()
    bpy.data.images.remove(img)


if phase=='shape':
    sheet('profiles',[(None,d) for d in [front,(0,-1,0),(1,0,0),(-1,0,0)]],2,380)
    sheet('angles',[(None,d) for d in [(0,0,1),(0,0,-1),angle,(-.7,-1,.44)]],2,380)
    moving = []
    for spec in specs:
        if ':' not in spec:
            continue
        name, motion, axis, amount = spec.split(':')
        obj = models[name]
        moving.append((obj, obj.location.copy(), motion, 'XZY'.index(axis), float(amount)))
    if moving:
        def pose(index):
            for obj, origin, motion, axis, amount in moving:
                travel = amount * index * .5
                if motion == 'slide':
                    obj.location[axis] = origin[axis] + travel
                elif motion == 'hinge':
                    # Swapping Unity Y/Z reverses the handedness of rotations.
                    obj.rotation_euler[axis] = -math.radians(travel)
            bpy.context.view_layer.update()
        sheet('details',[(None,angle)]*3,3,440,pose)
        pose(0)
    else:
        sheet('details',[(obj,angle) for obj in focus],len(focus),440)


def finish():
    progress('material channels')
    proof = np.vstack(swatches[::-1])
    img = bpy.data.images.new('Channels',proof.shape[1],proof.shape[0],alpha=False)
    img.pixels.foreach_set(np.dstack((proof,np.ones(proof.shape[:2]))).astype('f').ravel())
    img.filepath_raw = str(root/'channels.png')
    img.file_format = 'PNG'
    img.save()
    bpy.data.images.remove(img)
    bpy.ops.export_scene.gltf(filepath=str(root/'model.glb'),use_selection=True,
        export_format='GLB',export_tangents=True,export_animations=False)
    bpy.ops.object.select_all(action='DESELECT')
    scene.render.engine = 'CYCLES'
    scene.cycles.samples = 3 if small else 6
    scene.cycles.use_denoising = True
    scene.cycles.max_bounces = 3
    for i,(pos,energy,col) in enumerate([((-1,-1,1.3),60,(1,.9,.8)),((.7,1,1),74,(.76,.86,1)),
                                        ((1,-1,.35),26,(.86,.94,1))]):
        lamp = bpy.data.lights.new('Softbox'+str(i),'AREA')
        lamp.shape = 'RECTANGLE'
        lamp.size = extent*.95
        lamp.size_y = extent*.55
        lamp.energy = energy*extent**2
        lamp.color = col
        obj = bpy.data.objects.new(lamp.name,lamp)
        scene.collection.objects.link(obj)
        obj.location = center+Vector(pos)*extent
        obj.rotation_euler = (-Vector(pos)).to_track_quat('-Z','Y').to_euler()
    sheet('surface',[(focus[0],angle),(focus[0],(-1,.4,.28))],2,416)
    view(None,angle,1)
    progress('final lighting')
    scene.render.resolution_x = scene.render.resolution_y = 512 if small else 800
    scene.render.filepath = str(root/'finish.png')
    bpy.ops.render.render(write_still=True)
    progress('save and check GLB')
    bpy.ops.wm.save_as_mainfile(filepath=str(root/'source.blend'),compress=True)
    # Reimport the static exchange copy before releasing the result.
    expected = {o.name:(o.matrix_world.translation.copy(),o.parent.name if o.parent else '') for o in models.values()}
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=str(root/'model.glb'))
    imported = list(bpy.context.scene.objects)
    check(set(expected)=={o.name for o in imported} and not bpy.data.actions,'Check static part names.')
    check(sum(len(o.data.loop_triangles) for o in imported)==total,'Triangle mismatch after GLB import.')
    for o in imported:
        pivot,parent = expected[o.name]
        check((o.matrix_world.translation-pivot).length<.0001 and (o.parent.name if o.parent else '')==parent
              and len(o.data.uv_layers)==1 and len(o.material_slots)==1,'Check GLB transforms and materials.')


if phase=='material':
    finish()

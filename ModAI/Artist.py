"""Run only inside ModelGuard. Everything here, including this exporter, is untrusted by the host."""
import io
import json
import os
from pathlib import Path
import re
import struct
import sys
import traceback

import bpy
import numpy as np
from mathutils import Vector

scratch = Path(os.environ['MODLAB_SCRATCH'])


def phase(index):
    # Best-effort diagnostics for a native crash, never a validation signal.
    path = scratch / 'phase.bin'
    if path.exists():
        path.write_bytes(bytes([index]))


def require(ok, text):
    if not ok:
        raise ValueError(text)


def evaluate():
    if bpy.context.mode != 'OBJECT':
        bpy.ops.object.mode_set(mode='OBJECT')
    bpy.context.view_layer.update()
    originals = [o for o in bpy.context.view_layer.objects if not o.hide_render and
                 o.type in {'MESH', 'CURVE', 'SURFACE', 'FONT', 'META'}]
    require(0 < len(originals) <= 128, 'Leave 1 to 128 visible model objects.')
    # Flatten scale and rotation, retain world-space origins and nearest mesh parent.
    def ancestors(obj):
        while obj.parent:
            obj = obj.parent
            yield obj
    originals.sort(key=lambda o: sum(1 for _ in ancestors(o)))
    nodes, materials, chunks = {}, [], []
    total = 0
    for obj in originals:
        # Linking objects and applying modifiers invalidate evaluated RNA pointers.
        # Snapshot everything needed before mutating the scene again.
        graph = bpy.context.evaluated_depsgraph_get()
        src = obj.evaluated_get(graph)
        mesh = bpy.data.meshes.new_from_object(src, preserve_all_data_layers=True, depsgraph=graph)
        matrix = src.matrix_world.copy()
        slots = [s.material.original if s.material else None for s in src.material_slots]
        pivot = matrix.translation.copy()
        matrix.translation = Vector()
        mesh.transform(matrix)
        if matrix.determinant() < 0:
            mesh.flip_normals()
        mesh.update()
        total += len(mesh.loop_triangles)
        require(total <= 120000 and mesh.loop_triangles, 'Check triangle count on '+obj.name)
        name = re.sub('[^A-Za-z0-9_]', '_', obj.name)[:32]
        parent = next((nodes[a] for a in ancestors(obj) if a in nodes), None)
        node = bpy.data.objects.new('Evaluated', mesh)
        node.location = pivot
        bpy.context.scene.collection.objects.link(node)
        # Blender's tangent generator accepts only triangles and quads. Resolve caps
        # and modifier-generated n-gons before UV packing, baking and export.
        if any(len(face.vertices)>4 for face in mesh.polygons):
            tri = node.modifiers.new('Triangulate caps','TRIANGULATE')
            tri.min_vertices = 5
            tri.keep_custom_normals = True
            bpy.context.view_layer.objects.active = node
            bpy.ops.object.modifier_apply(modifier=tri.name)
            mesh = node.data
        nodes[obj] = (len(chunks), pivot)
        if not mesh.materials:
            mesh.materials.append(bpy.data.materials.new('Fallback'))
        for index,slot in enumerate(sorted({t.material_index for t in mesh.loop_triangles})):
            mat = slots[slot] if slot < len(slots) else mesh.materials[slot]
            if mat is None:
                mat = bpy.data.materials.new('Fallback')
            mesh.materials[slot] = mat
            if mat not in materials:
                materials.append(mat)
            part = name[:24]+'_slot'+str(index) if index else name
            chunks.append((node, part, nodes[obj] if index else parent, materials.index(mat), slot))
    # Bevels and mirrored modifiers can leave a few split normals facing through
    # their own face. Repair those corners before baking the tangent normal map.
    for obj in originals:
        mesh = chunks[nodes[obj][0]][0].data
        repair = set()
        for t in mesh.loop_triangles:
            if t.area <= 1.e-14:
                continue
            if t.normal.dot(sum((mesh.corner_normals[j].vector for j in t.loops), Vector())) <= 0:
                repair.add(t.polygon_index)
        if repair:
            normals = [n.vector.copy() for n in mesh.corner_normals]
            for index in repair:
                face = mesh.polygons[index]
                for j in face.loop_indices:
                    normals[j] = face.normal.copy()
            mesh.normals_split_custom_set(normals)
            mesh.update()
    for obj in originals:
        obj.hide_render = True
        obj.hide_set(True)
    require(len(chunks) <= 128 and len(materials) <= 16, 'Reduce parts or material slots.')
    return list(dict.fromkeys(x[0] for x in chunks)), chunks, materials, total


def layout(objects, keep):
    bpy.ops.object.select_all(action='DESELECT')
    for obj in objects:
        obj.select_set(True)
        mesh = obj.data
        if not keep:
            mesh.uv_layers.new(name='ModLab', do_init=False)
            mesh.uv_layers.active_index = len(mesh.uv_layers)-1
        require(mesh.uv_layers.active, 'Missing UVs on '+obj.name)
        mesh.uv_layers.active.active_render = True
    bpy.context.view_layer.objects.active = objects[0]
    if not keep:
        bpy.ops.object.mode_set(mode='EDIT')
        bpy.ops.mesh.select_all(action='SELECT')
        bpy.ops.uv.smart_project(angle_limit=.95, island_margin=.004, margin_method='FRACTION')
        bpy.ops.object.mode_set(mode='OBJECT')
    bpy.context.view_layer.update()


def maps(materials, size):
    # Bake all objects into common UV space. Unlinked sockets need no render.
    scene = bpy.context.scene
    scene.render.engine = 'CYCLES'
    scene.cycles.samples = 1
    scene.cycles.device = 'CPU'
    scene.render.bake.use_selected_to_active = False
    scene.render.bake.use_clear = False
    scene.render.bake.margin = max(2, size//128)
    scene.render.bake.normal_space = 'TANGENT'
    surfaces = []
    for mat in materials:
        tree = mat.node_tree
        output = tree.get_output_node('CYCLES')
        require(output and output.inputs['Surface'].is_linked, 'Connect a Principled surface on '+mat.name)
        bsdf = output.inputs['Surface'].links[0].from_node
        require(bsdf.type == 'BSDF_PRINCIPLED', 'End the shader graph with Principled BSDF on '+mat.name)
        target = tree.nodes.new('ShaderNodeTexImage')
        target.image = bpy.data.images.new('Bake', size, size, float_buffer=True, is_data=True)
        tree.nodes.active = target
        surfaces.append((tree, output, bsdf, target))
    def channel(key):
        normal = key == 'Normal'
        linked = any(p.inputs[key].is_linked for _, _, p, _ in surfaces)
        if linked:
            for tree, out, p, target in surfaces:
                if not normal:
                    emit = tree.nodes.new('ShaderNodeEmission')
                    sock = p.inputs[key]
                    if sock.is_linked:
                        tree.links.new(sock.links[0].from_socket, emit.inputs[0])
                    elif key == 'Base Color':
                        emit.inputs[0].default_value = sock.default_value
                    else:
                        emit.inputs[0].default_value = (sock.default_value,)*3 + (1.,)
                    tree.links.new(emit.outputs[0], out.inputs['Surface'])
                tree.nodes.active = target
                target.image.generated_color = (.5,.5,1.,1.) if normal else (0.,0.,0.,1.)
            require('FINISHED' in bpy.ops.object.bake(type='NORMAL' if normal else 'EMIT'), 'Bake failed for '+key)
        result = []
        for tree, out, p, target in surfaces:
            data = np.empty((size, size, 4), dtype='f')
            if linked:
                target.image.pixels.foreach_get(data.ravel())
                tree.links.new(p.outputs[0], out.inputs['Surface'])
            elif normal:
                data[:] = (.5,.5,1.,1.)
            else:
                data[:] = p.inputs[key].default_value
            rgb = np.clip(data[:,:,:3], 0, 1)
            if key == 'Base Color':
                rgb = np.where(rgb <= .0031308, rgb*12.92, 1.055*rgb**(1/2.4)-.055)
            data[:,:,:3] = rgb
            data[:,:,3] = 1
            result.append(np.rint(data*255).astype('u1'))
        return result
    colors, normals = channel('Base Color'), channel('Normal')
    metals, rough = channel('Metallic'), channel('Roughness')
    for c,n,m,r in zip(colors,normals,metals,rough):
        m[:,:,1:3] = 0
        m[:,:,3] = 255-r[:,:,0]
        yield c,n,m


def export(keep, shape_only=False):
    phase(3)
    objects, chunks, materials, total = evaluate()
    phase(4)
    layout(objects, keep)
    size = int(sys.argv[-1])
    while 12*size*size*len(materials)+total*144+16384 > 24*1024**2:
        size //= 2
    buf = io.BytesIO()
    def write(fmt,*args):
        buf.write(struct.pack('<'+fmt,*args))
    write('4sI',b'MDL1',len(materials))
    if shape_only:
        for _ in materials:
            write('I',64)
            buf.write(bytes(64*64*12))
    else:
        phase(5)
        for arrays in maps(materials, size):
            write('I',size)
            for a in arrays:
                buf.write(a.tobytes())
    phase(6)
    write('I',len(chunks))
    def unity(v):
        return v.x,v.z,v.y
    last_node = None
    for node,name,parent,mat,slot in chunks:
        mesh = node.data
        if node != last_node:
            mesh.calc_tangents()
            last_node = node
        uv = mesh.uv_layers.active.data
        triangles = [t for t in mesh.loop_triangles if t.material_index == slot and t.area > 1.e-14]
        require(triangles, 'Empty or degenerate geometry on '+name)
        ident = name.encode('ascii')
        write('I',len(ident))
        buf.write(ident)
        write('ii3fI',parent[0] if parent else -1,mat,
              *unity(node.location-(parent[1] if parent else Vector())),3*len(triangles))
        for tri in triangles:
            face = tri.normal
            require(face.length_squared > .98, 'Degenerate triangle on '+name)
            corners = [mesh.corner_normals[j].vector.copy() for j in tri.loops]
            flat = not (face.dot(sum(corners, Vector())) > 0)
            for j,normal in zip(reversed(tri.loops),reversed(corners)):
                loop = mesh.loops[j]
                tangent = loop.tangent.copy()
                sign = loop.bitangent_sign
                if flat or not .98 <= normal.length_squared <= 1.02:
                    normal = face
                    tangent -= normal * tangent.dot(normal)
                    tangent.normalize()
                if not .98 <= tangent.length_squared <= 1.02 or abs(tangent.dot(normal)) > .999:
                    # Collapsed UV corners have no unique tangent. Use the
                    # longest projected edge, never a zero vector or NaN.
                    a,b,c = (mesh.vertices[v].co for v in tri.vertices)
                    edge = max((b-a,c-a,c-b), key=lambda e:e.length_squared)
                    tangent = (edge - normal * normal.dot(edge)).normalized()
                    if tangent.length_squared < .98:
                        tangent = normal.orthogonal().normalized()
                write('12f',*unity(mesh.vertices[loop.vertex_index].co),*unity(normal),
                      *unity(tangent),1 if sign < 0 else -1,*uv[j].uv)
    (scratch/'asset.bin').write_bytes(buf.getvalue())
    phase(7)


try:
    bpy.ops.wm.read_factory_settings(use_empty=True)
    os.chdir(scratch)
    phase(1)
    import zipfile
    root = Path(__file__).parent
    if (root / 'modules.zip').is_file():
        with zipfile.ZipFile(root / 'modules.zip') as modules:
            modules.extractall(scratch / 'modules')
    sys.path[:0] = [str(root), str(scratch / 'modules')]
    spec = json.loads(Path(__file__).with_name('model.json').read_bytes())
    scope = {'__name__':'__main__','bpy':bpy,'np':np,'keep_uv':False}
    phase(2)
    exec(compile(spec['python'], 'specialist.py', 'exec'), scope)
    export(scope['keep_uv'], spec.get('shapeOnly', False))
except BaseException as error:
    frames = traceback.extract_tb(error.__traceback__)
    lines = [str(f.lineno) for f in frames if f.filename == 'specialist.py']
    diagnostic = 'Script lines '+','.join(lines[-3:])+' '+type(error).__name__+' '+str(error)
    (scratch/'issue.txt').write_text(diagnostic[:960], encoding='utf8')
    raise

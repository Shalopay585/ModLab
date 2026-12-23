"""Shared modeling vocabulary. The same dimensions and materials produce the same mesh in every sandbox."""
import bpy
from mathutils import Vector


def finish(kind="metal", color=(.22, .26, .28)):
    from blender_cad.material import Metal, Wood, Rust, Leather, Concrete, Fabric, build_material
    layer = Metal(color=(*color, 1.0), roughness_min=.22, roughness_max=.5) if kind == "metal" else {
        "wood": Wood, "rust": Rust, "leather": Leather, "concrete": Concrete, "fabric": Fabric
    }[kind]()
    return build_material(layer)


def mesh(name, solid, material):
    data = bpy.data.meshes.new(name)
    data.from_pydata(solid.vertices.tolist(), [], solid.faces.tolist())
    data.update()
    obj = bpy.data.objects.new(name, data)
    bpy.context.collection.objects.link(obj)
    data.materials.append(material)
    return obj


def pedestal(name="Pedestal", diameter=.05, height=.007, color=(.22, .26, .28)):
    import trimesh
    profile = [(0, 0), (.92, 0), (1, .18), (1, .37), (.95, .44),
               (.93, .52), (.93, .68), (.96, .73), (.94, .88), (.86, 1), (0, 1)]
    body = trimesh.creation.revolve([(r*diameter*.5, z*height) for r,z in profile], sections=48)
    return mesh(name, body, finish("metal", color))


def panel(name, size, at, material, bevel=0, segments=3):
    """CAD box, centered at at. Keep the bevel editable until export."""
    from blender_cad import Box, Mode
    part = Box(*size, mode=Mode.PRIVATE).part
    part.show()
    obj = part.obj
    obj.name = name
    obj.location = at
    obj.data.materials.append(material)
    if bevel:
        edge = obj.modifiers.new("Edge", 'BEVEL')
        edge.width = min(bevel, min(size)*.48)
        edge.segments = segments
        edge.harden_normals = True
    return obj


def variant(name, source, at, material=None):
    """Independent evaluated mesh, including the source's baked modifiers."""
    bpy.context.view_layer.update()
    from mesh_workbench import geometry
    obj = geometry.fork(source, name)
    obj.location = at
    if material is not None:
        obj.data.materials.clear()
        obj.data.materials.append(material)
    return obj


def lathe(name, profile, at, material, sides=32):
    import trimesh
    obj = mesh(name, trimesh.creation.revolve(profile, sections=sides), material)
    obj.location = at
    return obj


def pipe(name, start, end, radius, material, sides=16):
    import trimesh
    a, b = Vector(start), Vector(end)
    solid = trimesh.creation.cylinder(radius, (b-a).length, sections=sides)
    obj = mesh(name, solid, material)
    obj.location = (a+b)*.5
    obj.rotation_mode = 'QUATERNION'
    obj.rotation_quaternion = (b-a).to_track_quat('Z', 'Y')
    return obj


def cable(name, points, radius, material, smooth=True):
    curve = bpy.data.curves.new(name, 'CURVE')
    curve.dimensions = '3D'
    curve.bevel_depth = radius
    curve.bevel_resolution = 2
    curve.resolution_u = 5
    curve.use_fill_caps = True
    spline = curve.splines.new('BEZIER' if smooth else 'POLY')
    nodes = spline.bezier_points if smooth else spline.points
    nodes.add(len(points)-1)
    for node, point in zip(nodes, points):
        node.co = tuple(point) if smooth else (*point, 1)
        if smooth:
            node.handle_left_type = node.handle_right_type = 'AUTO'
    obj = bpy.data.objects.new(name, curve)
    bpy.context.collection.objects.link(obj)
    curve.materials.append(material)
    return obj


def fasteners(name, centers, radius, material, axis=(0,-1,0), bolts=False):
    """One mesh of domed rivets or hexagonal bolt heads. Centers sit on the surface."""
    import trimesh
    head = (trimesh.creation.cylinder(radius, radius*.66, sections=6).apply_translation((0,0,radius*.33))
            if bolts else trimesh.creation.revolve([(0,0),(radius,0),(.95*radius,.28*radius),
                (.68*radius,.55*radius),(0,.68*radius)], sections=12))
    head.apply_transform(trimesh.geometry.align_vectors((0,0,1), axis))
    return mesh(name, trimesh.util.concatenate([head.copy().apply_translation(c) for c in centers]), material)


def _bars(name, segments, width, depth, material):
    import trimesh
    solids = []
    for start, end in segments:
        a, b = Vector(start), Vector(end)
        solid = trimesh.creation.box((width, depth, (b-a).length))
        solid.apply_transform(trimesh.geometry.align_vectors((0,0,1), (b-a).normalized()))
        solids.append(solid.apply_translation((a+b)*.5))
    return mesh(name, trimesh.util.concatenate(solids), material)


def truss(name, span, height, cells, width, at, material):
    """XZ truss with alternating diagonals. Local origin at bottom center."""
    p = [(-span*.5+i*span/cells, 0, height*(i%2)) for i in range(cells+1)]
    rails = [((-span*.5,0,h), (span*.5,0,h)) for h in (0,height)]
    obj = _bars(name, rails+list(zip(p,p[1:])), width, width, material)
    obj.location = at
    return obj


def window(name, size, at, material, width, columns=2, rows=2):
    """XZ frame and muntins, centered. Size is outer XYZ dimensions."""
    x, depth, z = size
    w, h = (x-width)*.5, (z-width)*.5
    vertical = [w*(2*i/columns-1) for i in range(columns+1)]
    horizontal = [h*(2*i/rows-1) for i in range(rows+1)]
    bars = [((u,0,-h),(u,0,h)) for u in vertical]
    bars += [((-x*.5,0,v),(x*.5,0,v)) for v in horizontal]
    obj = _bars(name, bars, width, depth, material)
    obj.location = at
    return obj


def weathered(name, color, wear, scale=18, metallic=.65, roughness=.38):
    """Paint with correlated worn pigment, roughness and microrelief."""
    material = bpy.data.materials.new(name)
    tree = material.node_tree
    shader = tree.nodes.get("Principled BSDF")
    shader.inputs['Metallic'].default_value = metallic
    noise = tree.nodes.new('ShaderNodeTexNoise')
    noise.inputs['Scale'].default_value = scale
    noise.inputs['Detail'].default_value = 5
    ramp = tree.nodes.new('ShaderNodeValToRGB')
    for stop, value, pos in zip(ramp.color_ramp.elements, (color,wear), (.51,.64)):
        stop.color = (*value,1)
        stop.position = pos
    rough = tree.nodes.new('ShaderNodeMapRange')
    rough.inputs['To Min'].default_value = roughness
    rough.inputs['To Max'].default_value = min(1, roughness+.35)
    bump = tree.nodes.new('ShaderNodeBump')
    bump.inputs['Strength'].default_value = .18
    bump.inputs['Distance'].default_value = .00035
    for dest in (ramp.inputs[0], rough.inputs[0], bump.inputs['Height']):
        tree.links.new(noise.outputs['Fac'], dest)
    for node, slot in ((ramp,'Base Color'), (rough,'Roughness'), (bump,'Normal')):
        tree.links.new(node.outputs[0], shader.inputs[slot])
    return material

def loft(name, rings, material, pivot=(0,0,0), sides=16, smooth=1, parent=None):
    """Closed elliptical cross sections, with absolute centers and pivot in Blender space."""
    import math
    if not 2 <= len(rings) <= 96 or not 6 <= sides <= 64 or smooth not in (0,1,2):
        raise ValueError("Check ring count, sides and smoothing")
    verts, faces = [], []
    for i,(x,y,z,rx,ry) in enumerate(rings):
        if min(rx,ry)<=0 or (i and z<=rings[i-1][2]):
            raise ValueError("Positive radii and increasing heights required")
        for j in range(sides):
            a = math.tau*j/sides
            verts.append(Vector((x+rx*math.cos(a),y+ry*math.sin(a),z))-Vector(pivot))
            if i:
                u = (i-1)*sides+j
                v = (i-1)*sides+(j+1)%sides
                faces.append((u,v,v+sides,u+sides))
    faces.extend([tuple(reversed(range(sides))),tuple(range(len(verts)-sides,len(verts)))])
    data = bpy.data.meshes.new(name)
    data.from_pydata(verts,[],faces)
    data.update()
    obj = bpy.data.objects.new(name,data)
    bpy.context.collection.objects.link(obj)
    data.materials.append(material)
    obj.location = pivot
    if parent:
        bpy.context.view_layer.update()
        obj.parent = parent
        obj.matrix_parent_inverse = parent.matrix_world.inverted()
    for face in data.polygons:
        face.use_smooth = bool(smooth) or len(face.vertices)==4
    if smooth:
        sub = obj.modifiers.new("Contour","SUBSURF")
        sub.levels = sub.render_levels = smooth
    return obj


def sculpt(obj, resolution=50):
    """Voxel union and gentle smoothing for a single static mesh with overlapping volumes."""
    if obj.type!='MESH' or not 12 <= resolution <= 96:
        raise ValueError("Use a mesh and 12-96 voxels across")
    bpy.context.view_layer.update()
    span = max(v.co.length for v in obj.data.vertices)
    remesh = obj.modifiers.new("Fuse volumes","REMESH")
    remesh.mode = 'VOXEL'
    remesh.voxel_size = max(.0005,2*span/resolution)
    remesh.use_smooth_shade = True
    smooth = obj.modifiers.new("Soften","SMOOTH")
    smooth.iterations = 3
    return obj

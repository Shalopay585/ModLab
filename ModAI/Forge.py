"""Shared modeling vocabulary. The same dimensions and materials produce the same mesh in every sandbox."""
import bpy
import trimesh
from blender_cad.material import Metal, Wood, Rust, Leather, Concrete, Fabric, build_material
from mesh_workbench import geometry


def finish(kind="metal", color=(.22, .26, .28)):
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
    profile = [(0, 0), (.92, 0), (1, .18), (1, .37), (.95, .44),
               (.93, .52), (.93, .68), (.96, .73), (.94, .88), (.86, 1), (0, 1)]
    body = trimesh.creation.revolve([(r*diameter*.5, z*height) for r,z in profile], sections=48)
    return mesh(name, body, finish("metal", color))

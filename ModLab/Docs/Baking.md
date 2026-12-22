# Static bounce lighting for authored scenes

For a new room, courtyard or indoor level, add a single bake call in the mod's `Start`. Create the geometry, colliders, lights and materials in `Install`. Start runs with the proposed level and mod root active. Do not call the baker during installation, every frame or from the Editor.

```csharp
BakedLighting bounce;
void Start()
{
    var area = new Bounds(new Vector3(0, 3, 0), new Vector3(14, 6, 12));
    bounce = BakedLighting.Bake(this, transform, area, spacing: 2f, rays: 64, gain: 1f);
}
```

The server supplies the helper source for `BakedLighting.Bake` with the mod for review and compilation. Keep the call in the gameplay script. Do not write another class with this name. No Editor, files, server calls or shared lightmap edits are needed for playback.

- Use world-space probe bounds near the visible geometry. Group static receivers under the supplied owned root. Give bounce surfaces a non-trigger collider and MeshRenderer on the same object. The baker samples the scene sun and up to twelve active lights owned by this mod. Use an untextured emissive material for a luminous wall. Keep moving bodies outside the static bake.
- Each probe traces a sphere of directions and tests light visibility from each hit. It stores one diffuse bounce in six directional colors. `bounce.Sample(worldPosition, worldNormal)` interpolates that field for custom shading. `bounce.ProbeCount` reports the actual grid size. There are up to 512 probes, 16–128 rays per probe and 512 receiving material slots per bake. Start small for a fast first frame.
- For automatic application use opaque Lit materials copied from `Surface` with emission disabled. The helper samples the receiver bounds and stores average indirect light on a private copy via the emission channel. Split long surfaces into sections for finer variation. Transparent, already emissive, textured-emission PBR materials and rigidbody receivers keep their shaders. For those, sample the field directly. Base colors approximate material albedo. Geometry with no collider cannot block rays.
- This is a runtime probe bake. It recreates the static field when a level opens. No animation, per-texel lightmaps, Unity Progressive Lightmapper or APV data is generated. Use [scene lighting](PlayerModules.md) for realtime reflection probes, pre-baked playground settings or dynamic indirect light. The owner releases private materials with the mod.

**Check** · Place a red wall near a gray cube and illuminate the wall with an owned light. Compare the cube's indirect tint at gain 0 and gain 1, then disable the mod to check cleanup.

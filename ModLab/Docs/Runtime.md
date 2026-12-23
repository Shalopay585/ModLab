# Game runtime

The Live build uses the editable SampleScene and LiveSession. The old fixture player, S1 and S2 builds remain historical baselines. Source files below are in `Assets/ModLab/`.

## Session and level

Open **Mod Lab → Open playable level** to edit `Assets/Scenes/SampleScene.unity`. The outdoor range, props, colliders and shared materials in Scenes/RangeMaterials are serialized. Keep LevelItem keys stable and unique. The generated level catalog includes keyed objects, positions, scales and material names. Put ordinary visual additions in the scene. Use **Mod Lab → Assign missing level IDs** for newly added mesh renderers. Check duplicates when copying keyed items. Save the scene before packaging. The six movable crates share Scenes/MovableCrate.prefab. Use prefab:Crate to change the family or a range-NNN key for one instance. Avoid renaming keyed materials. Playground.Create is the original one-time generator.

In the supervised player, hold Left Alt during gameplay to release capture for dragging the Windows frame or maximizing. Releasing Left Alt restores normal camera control. Esc opens the separate manager and pauses the game. Preserve these controls in generated scripts.

LiveSession starts from Bootstrap or SampleScene. The persistent player owns the camera, CharacterController, motion and spell selection. A level is scenery only. In normal Editor Play Mode test the base scene with WASD, Shift, Space and mouse. Esc releases the cursor and pauses. Use the supervised build for real prompts, reviewed installs and generated routes. Never load submitted assemblies in the Editor.

LevelSession stages a fresh additive copy on a change to the active level designs. It applies modifications to that copy, hides the prior roots, checks the same player's capsule for clearance and searches nearby supported ground if required. It retires the old scene after success and restores it on staging failure. Replacing a level resets level-local physics props. Changes to the enabled set rebind scripts and can reset mod-local timers, projectiles and object state. The player persists.

### Direct scene destinations and lighting

Esc → Scenes lists Outdoor playground plus enabled additions. Installing a separate scene makes it available for Enter. A replacement changes the playground entry in place. A signed sceneMode of add requires spawn [x,y,z,yawDegrees] in world space at clear feet height over a floor collider. The level starts with the outdoor range disabled and its lighting roots available. Build all geometry in Install. Use replace for a playground edit, including lighting. Keep its original spawn with [] or specify a new one. Use global and [] for portable gameplay. A dependency on scene.playground scopes a reader to the base destination. Map installation precedes portable mods.

LevelSession and LabPlayer move the existing character on travel, clear inherited momentum and apply the new facing. The verified landing becomes the fallback after a fall. The active choice survives a local relaunch. Disabling the current destination returns to the playground. A same-map revision with an unchanged spawn keeps the current player position where possible.

Use scene-local lights, reflection probes, RenderSettings, private URP volumes and materials. Acquire ScenePipeline in Install to edit a private pipeline asset. Leave shared renderer data alone. EnableRealtimeGI(strength) opts into one-bounce ambient lighting. SceneLighting traces surfaces around the view, samples live lights and emissive materials and updates one diffuse ambient probe. This is an approximation. A Studio replacement with baked=true selects the precomputed BakedPlayground copy with native lightmaps and Adaptive Probe Volumes. Keep its static geometry aligned. Player-authored levels cannot run a new editor bake. SceneQuality restores common quality and pipeline settings. Undo any extra global changes in Uninstall.

### Studio camera and volume shaders

Each active plugin can register its own ScriptableRenderPass instances in Install via RegisterRenderPass. The game enqueues them on the persistent gameplay camera. Use URP RenderGraph, declare inputs and release private resources in IDisposable.Dispose. Uninstall detaches the passes. Leave the shared renderer alone.

Surge supports stream kernels in extended views. The compiler packages independent shaders with a signed dispatch plan. StreamPass owns FP32 item slots, histogram sorting, a separate reconstruction grid and optional depth-tested indirect sprites. ViewPass reserves the signed capacity. Changing active item count alone preserves state. Resizing the grid resets it. See the compute section of the worker contract for syntax. Older fields retain their original bindings.

Tide adds optional extended fields. A pass with extended=true reserves at most size.x × size.y × size.z × 160 bytes plus render targets. Use SetFieldStep on the main thread for active dimensions within that envelope and 1–4 substeps. Steps × phases per step cannot exceed the signed phase count. Each substep gets six persistent RGBA16F fields and clears 16 atomic integer channels per voxel. SetFieldParameter supplies 16 float4 parameters. ReportAdd and ReportMax reduce into 64 frame counters. ReadFieldStats yields delayed values and GPU milliseconds for compute and drawing when available. No CPU wait for readback. Grid changes, display resize and rebuilding ray geometry can reset field contents. Move simulated walls with parameters to retain water. ModLabDynamic=1 on a material excludes it from static ray geometry. Moving objects need their own ray intersection model.

Nova adds phased compute and optional DXR lighting. Each view provides phases (default one) and bounces (default zero). Multiple phases share three ping-pong RGBA16F volumes plus a signed integer atomic scratch grid. Read prior outputs via Previous, PreviousAux, PreviousExtra and integer LoadCell, LoadAux, LoadExtra. Set voxel, aux and extra for each phase. Phase() starts at zero, Initial() marks a newly allocated field, Delta() supplies frame seconds. Use Scatter(cell, int4) then Gather(cell) in later phases only. Field, FieldAux and FieldExtra sample the final results. A resize or scene geometry rebuild reallocates the fields. A positive bounce count with trace enables HardwarePath(uv) if available on DXR 1.1. Use alpha to detect support. A separate D3D12 queue integrates static scene triangles using the same adapter and a shared fence. control.w selects mirror probability. The scene copy excludes transparent and unreadable meshes. ProBuilder 6.1.4 is included. See [baking](Baking.md) and [player modules](PlayerModules.md).

Each item in views creates a separate pass. Order follows opaque, sky, transparent, hdr, post, then insertion order. The previous composite feeds the next effect. ViewPass supplies camera color, per-pixel world ray and depth, main light, time, ViewControl and ViewTint. Use SetPassParameters(index,control,tint) for independent vectors. Divisor 1 uses camera resolution. Each field can choose its own size, lower a dimension to 1 for planar effects and read the last frame with Previous(uvw). Field(uvw) samples the new volume. Avoid excessive GPU work. March integrates the authored medium. Clouds and CloudLight use one drifting density function for sky and shadows.

With trace enabled RayScene indexes readable opaque MeshFilter triangles in the staged scene for software ray tracing in the view shader. The shared index grows with mesh complexity and available memory. It skips oversized submeshes and uses per-submesh tint and emission. RefreshRayScene requests a new snapshot following a major geometry change. It does not continuously track moving objects. Test occlusion, camera motion, resizing and disabling. Check the original appearance returns after scene travel.

Visual jobs use Preview.cs on an isolated copy. Supply previewKey and previewDelay in seconds for a single letter key or left click. Compose the scene for the spawn camera and keep gameplay independent of the preview. The last frame looks up and right when no action is requested.

### RTXPT scene fields (0.2.0)

Use only on an added scene. Use a post view with extended=true, trace=false, bounces=0, phases=2, divisor=1, size=[2048,64,64], empty medium. The field below is a complete geometry and shading example. The pixel shader samples Field and Reconstructed. This requires DX12, inline DXR 1.1, Shader Model 6.6 with native 16-bit types and enough memory. Use an earlier compatible revision on unsupported systems.

```hlsl
rtxpt 2
box 1 -9 -1 -9 9 0 9
sphere 2 0 1 3 1
cylinder 3 3 0 2 .5 2
surface
hit.baseColor=mat==2?float3(1,.2,.1):float3(.6,.65,.7);
hit.roughness=.4;
lights 2
source.center=float3(id==0?-1:2,4,1);
source.u=float3(2,0,0);
source.v=float3(0,0,2);
source.energy=4;
```

Each shape has a positive material id then box minimum and maximum, sphere center and radius, or vertical cylinder bottom center, radius and height. Use up to 64 shapes, including at most twelve spheres. Use 1–32 rectangular emitters, zero-based id. u and v are full width and height vectors. cross(u,v) points into the room. The surface body receives o, d, dist, mat, n, inside, bounce, cone, spec, enhance as in the earlier field. Supply baseColor, roughness, metal, emission, lamp (explicitly sampled emission), ior and absorption via hit. Keep both callbacks flat and math-only. No field body follows lights. The signed renderer executes sparse SHaRC training, resolve and query, feedback-guided NEE-AT and, when RR is inactive, ReSTIR DI and GI. Avoid a second cache.

SetFieldStep uses (2048,min(64,ceil(pixels/2048)),ceil(pixels/131072)), two phases and one step. SetPassParameters control.x is total segments (1–65). Use tint.x as an epoch changing on resets, tint.z positive for local filtering, tint.w 0 normal, 1 single or 2 split. SetFieldParameter slots 0,1,2 are forward, right and up with the last two scaled by the half FOV tangents. Slot 3 is trace width and height followed by reciprocal grid Y and Z. Slot 4.zw is the shared camera jitter. Submit the opposite sign to SetReconstruction. Slots 11 and 12 hold previous eye and forward with previous jitter x and y in w, 13 and 14 hold previous right and down divided by their half FOV tangents. Slot 15.x enables SHaRC above 0.5, z is a run id, w requests 1–16 paths per pixel. Start with 1–2. Supply all of these even without DLSS. The frame is top down. Field.rgb contains linear light, FieldDrift.rgb a single sample. Address pixel i at cell (i%2048,(i/2048)%64,i/131072).

ReadFieldStats counters are asynchronous. 60 acknowledges a GPU dispatch, 61 indicates SHaRC enabled, 62 is the submitted reconstruction mode, 58 counts emitters, 59 counts sampled ReSTIR pixels, 2 sampled pixels, 3 sampled pixels with at least one SHaRC hit, 4 total hits among these samples. Programs compiled starting in 0.2.1 also count sampled pixels with populated DI and GI reservoirs in 56 and 57. Use renderer confirmation from SetReconstruction to show RR or SR. Avoid stale status after mode changes.

### Procedural RTXPT fields (0.1.1)

Use an extended view, trace=false, bounces=0, empty medium and 2–128 phases. The complete field is at most 32768 characters. These lines and section names are literal.

```hlsl
rtxpt 1
surface
hit.hitDistance=1;
hit.worldPos=o+d;
hit.baseColor=float3(.5,.4,.3);
hit.normal=-d;
light
L=normalize(float3(lightUV,1));solidAngle=1;radiance=1;
field
float3 dir=normalize(uvw);
RtxHit h=RtxSurface(eye,dir,0,0,true,true);
float3 indirect;float secondary,reflected;
voxel=float4(RtxIntegrate(uint2(uvw.xy*8),Phase(),eye,dir,h,6,true,false,indirect,secondary,reflected),1);
```

Replace the example constant hit with your nearest positive intersection. Surface inputs are float3 o,d, int bounce, float2 cone, bool spec,enhance. Set hit.worldPos, normal, baseColor, hitDistance (negative misses), roughness, metal, emission and tag. Set lamp for emission sampled by the light callback. For glass set ior, inside and float3 absorption. Optional fields include cone, curvature, material and delicate. In light, use shadowOrigin, hitPos, normal and lightUV in [-.5,.5) to set unit L, visibility-weighted radiance and solidAngle. Both callbacks use flat math without loops, writes to GPU resources or nested queries.

In field, call RtxSurface at most twice and RtxIntegrate once outside authored loops. Pass pixel, sample index, origin, normalized direction, primary hit, segment budget (1–65), enhance (split first lobes), reuse (omit the cached branch), then three outputs for indirect light and secondary and reflection tags. Reuse only with a validated indirect cache. A completed integration at pixel zero reports counter 60. This compute path embeds NVIDIA RTXPT 1.9 IntroSample with analytic geometry. Supply your own camera, accumulation, projection, motion and reconstruction guides. Keep sampling low and check GPU time. The DXR mesh path is separate.

### Delta GPU1

An extended camera pass with `pixel="graph"`, empty medium, zero bounces and field starting with `gpu 1` uses complete HLSL stages. This replaces the snippet in that one pass. The frame context supplies linearClamp at s0 and Frame at b0. The host compiles all source with no include resolver. Only approved source and signed bytecode pass through the broker. Keep every loop bounded and use explicit registers. Author at most 192 KiB of ASCII and 1 MiB of combined compiled shaders.

Declare resources and commands one per line before the first shader section. Use unique ASCII identifiers. Up to 64 private resources per graph share a 4 GiB ceiling and the mod's smaller live graphics budget. Prefer modest initial dimensions. Resizing the view or calling SetFieldStep with new dimensions creates a new allocation. SetFieldStep sets active size, permitted commands per tick, steps (1–4) and dt. Steps times the command budget must fit the signed phases. N is twice the product of the three active dimensions, up to 16,777,216 elements. W and H are view pixels after divisor. Use a positive integer, N, W, H or a ceiling division such as N/256 for dimensions and counts.

- `buffer name stride count`, `append name stride count` or `counter name stride count` makes a structured buffer. Use matching HLSL types with 4–2048 byte stride aligned to 4. A single buffer may occupy up to 1 GiB. Use AppendStructuredBuffer and ConsumeStructuredBuffer in separate dispatches or IncrementCounter on an RWStructuredBuffer with counter.
- `texture name format width height` creates a 2D render target with SRV and UAV. Use `volume name format width height depth` for 3D compute storage. Formats r, rg, rgba are 32-bit float per channel. Use r16, rg16, rgba16 for half precision. Use distinct input and output views when filtering.
- Commands start with init (first frame), tick (each substep), or frame (once after all substeps). Each stage retains its declared order. At most 128 commands total. Append `if=5` to enable a command only when float component 5 of the flattened liveParameters array is positive, numbered 0–63.
- `tick cs name x y z inputs outputs` dispatches group counts, each up to 65,535. Define arbitrary legal numthreads on main in @name. Use at most 16 SRVs in order t0 onward and eight private UAVs u0 onward. Use comma lists without spaces or a dash for no inputs. Read-only external inputs are scene (HDR), rays (world direction.xyz and distance.w), and tree (requires trace). An output named stats maps to the private RWBuffer<int> with 64 entries, cleared per frame. ReadFieldStats gives delayed counters and GPU timings, with the draw interval covering all frame commands.
- `frame draw name blend vertices instances inputs outputs` pairs @name_vs and @name_ps. Use SV_VertexID and SV_InstanceID with triangle lists. The input list binds to both stages. Blend is replace, add, min, max or alpha. Outputs are up to eight equally sized private textures, or out for the final HDR pass. Write out once using unconditional frame draw replace. Cover every pixel. The result alpha composites over the camera.
- `tick clear name 0` zeros a resource and resets its hidden counter. Textures support other finite constants. `frame swap a b` exchanges identical allocations. `tick count source dest` copies the hidden append or counter count into the first element of a regular uint buffer.
- For a draw, `indirect=name` takes instance count from uint buffer element 0, clamped to instances. With cs the same flag changes x to threads per group, y to maximum items and z must equal 1. The trusted GPU helper rounds the clamped item count up to whole groups. Still guard tail threads in HLSL.
- @shared optionally supplies common HLSL. Each following @section defines main for its stage. Frame includes time, pixel (inverse view size), eye, sun, sunlight, control, tint, pathCorner, pathRight and pathDown (top-left ray and corner differences), liveSize, liveStep (zero-based step, step count, phase budget, dt), liveParameters[16] and unused3 (first frame). Use normalized corner interpolation for perspective rays. No raw game textures, external files or native handles.

A minimal field with phases=2 and size=[1,1,1] follows.

```hlsl
gpu 1
texture colors rgba16 W H
frame cs grade W/8 H/8 1 scene colors
frame draw present replace 3 1 colors out
@grade
Texture2D<float4> src:register(t0);
RWTexture2D<float4> dst:register(u0);
[numthreads(8,8,1)]
void main(uint2 i:SV_DispatchThreadID){
    uint w,h;dst.GetDimensions(w,h);
    if(i.x<w && i.y<h)dst[i]=float4(src[i].rgb*float3(1,.96,.9),1);
}
@present_vs
float4 main(uint i:SV_VertexID):SV_Position{return float4(i==1?3:-1,i==2?3:-1,0,1);}
@present_ps
Texture2D<float4> src:register(t0);
float4 main(float4 p:SV_Position):SV_Target{return src[uint2(p.xy)];}
```

### Aurora RTXPT

Windows prefers Direct3D 12 with Direct3D 11 fallback. Existing camera, material, stream and GPU1 shaders retain their bindings through D3D11On12. On a DX12 trace view with one to eight bounces use `SetRTXPT(index, true, roughness, metallic, skyIntensity)` to opt in to NVIDIA RTXPT 1.9 IntroSample. Pass finite values from 0 to 1 for roughness and metallic and 0 to 16 for sky intensity. The renderer floors roughness at 0.025. The return value is 1 after submission, 0 while pending or disabled and −1 when unsupported. Poll from the main thread. Disable to return to the original hardware path.

Use `HardwarePath(uv)` in the view pixel shader. It returns progressive linear RGB and alpha 1 when a hardware image exists. Provide a normal scene fallback at zero alpha. Alpha alone cannot identify the selected pipeline. Material settings affect the entire opaque triangle snapshot. Per-face tint and emission, the main directional light, sky and camera rays come from the host. Rebuild explicitly with `RefreshRayScene()` after geometry changes. Snapshot limitations still apply. This integration uses the NVIDIA sample's GGX, visible normal sampling and light sampling on a DXR 1.1 compute queue. It does not automatically use DLSS, SHaRC or ReSTIR. No dynamic scene injection.

### Prism reconstruction

Prism supports one active DLSS view at a time. Use an extended field without stream kernels. After SetFieldStep, call SetReconstruction(index, mode, width, height, jitter, reset) each frame. Mode 2 combines NVIDIA Ray Reconstruction and upscaling on fresh noisy radiance. Mode 1 upscales an already filtered image. Mode 0 disables reconstruction. A positive return identifies the last successful mode, zero means pending or off and a negative result means unavailable. On failure switch to mode 0 and use a local fallback. Check the graphics budget before choosing a large field. The extra reservation is 256 MiB plus 48 bytes per input pixel and 32 per output pixel.

Choose input dimensions within the active field capacity and output view. Start at native size. SR controls the input scale independently of denoising. Quality uses two thirds of the view on each axis. Use mode 2 once for RR at native size or with SR upscaling. A validated indirect diffuse cache can run while tracing. Keep direct lighting and reflections current. Leave full-image history and denoising to RR. When using a local noise filter with mode 1, filter the current input grid before SR and preserve depth and motion.

For a shared sample offset J in top-left input pixels, trace at `cell + .5 + J` and pass **−J** to SetReconstruction. These arguments describe ray position and viewport displacement respectively. Measure motion as previous minus current projected position with unjittered matrices, in input pixels. Reset history on cuts, optical changes, mode switches and resizes. Supply linear color and forward depth. RR also requires world normals, roughness, albedos and reflected distance. See the compute contract for channel layout. Sample Reconstructed(uv) at fixed top-left output UVs. On zero alpha, compensate the raw fallback for J. Apply tone mapping and overlays afterwards. Verify motion, resizing and teardown. Neither mode changes unrelated cameras.

### Direct 3D models

Declare each distinct modeled asset once in `models`. During `Install`, call `GameObject cup = Model("Cup");` with its exact literal ID. Each call returns a separate instance under the mod root with local coordinates in meters, Y up and Z forward. Set local position and orientation before leaving Install. Get a required direct child with `cup.transform.Find("Lid")`. Store its original local transform before moving it. No animations or colliders are implicit. Add mod-owned collisions as needed.

Instances share private meshes and URP Lit materials within the installation. Clone and own any mesh or material you need to edit separately. The mod root owns the templates and instances. Keep them under that root. Teardown releases the geometry, textures and materials. The installed data includes the assets offline.

### Direct material shaders

In the Studio build a Direct plugin may provide an array of art entries, each with a material description, an HLSL pixel shader body an animation flag and a resolution. A visual description produces a photographic base color tile. An empty description selects a white input for fully procedural shaders. Keep the description identical to reuse the original PNG on an update.

During Install assign Finish(index) with a zero-based slot to a renderer's sharedMaterial. Slots are private, reusable and owned by the revision. Supply UVs, tangents and plausible texture scale. Clone the material with Own(new Material(Finish(0))) when instances need individual parameters. MaterialPass runs before Install, queues the draw and retires its resources with GameMod. The five linear render targets feed URP Lit albedo, tangent normal, metallic/occlusion/smoothness, height and emission. The shader estimates maps from the same input and can replace those estimates. Choose resolution per material. Animated maps run at up to 30 updates per game second. Pausing stops animation.

Write the body of Shade(float2 uv, inout Surface s) using time, pixel, Photo, HeightAt and Noise. Set s.color, s.normal, s.metallic, s.roughness, s.ao, s.height and s.emission. The final lighting pass belongs to URP. Use views for camera effects or private volume compute. The material path does not replace the vertex shader. Never include resource declarations, directives or loops. Check wet and dry regions at a grazing angle, then toggle the mod to check cleanup.

## Content and spells

Design is the portable editable description. ModelFactory builds local hierarchies from primitives, revolved profiles and indexed meshes. Materials derive from LabSurface with generated textures. Surface edits affect a copied object by key or the instances using the named material in the staged scene. The original asset is untouched. A fresh design provides a new level layout over the template lighting. General Unity YAML and arbitrary prefab imports are outside this format.

Spellbook maps 1 to Fireball, 2 to Ice projectile and 3 to Telekinesis. Select a digit then cast with left mouse. Spells act on nearby physics bodies. Replace a spell by its slot or add one in 4–9. The throwaway project compiles a fixed wall-ride example separately. In the bounded profile only that example uses direct C# hooks.

## Manager and installation

Esc opens the protected game overlay. An accepted job resumes play. The status strip tracks concurrent jobs. Create keeps a separate card for each active request and review. Cancel individual jobs or inspect their activity without losing other results. History retains outcomes. Review a verified package or previous revision before activation. Up to eight compatible mods can run in each scene. A matching replacement or a replacement of a declared dependency blocks activation. Profile switches, recoverable Trash and offline startup retain local packages and history. The in-game command channel receives only a verified set, pause, resume or disable. All profile, job and library decisions belong to the protected controls.

## Live settings

Direct scripts can declare up to 32 stable options with constant literal arguments. Read them from the active GameMod instance during gameplay. Install starts with defaults. The supervisor sends compatible local changes on Resume, so avoid caching initial values. Example calls include `Tune("speed|Speed|8|1|25|m/s")`, `Switch("trail|Trail|1")`, `Tint("fog|Fog|55AAFF")` and `Choice("mode|Mode|A|A|B")`. Numbers use invariant decimal notation and colors use six RGB hex digits. Use a short alphanumeric ID per option and a clear player label.

Use `Pressed("dash|Dash|G")` for a key edge and `Held("dash|Dash|G")` for sustained input. Both read the same binding. Letters, digits named Digit0 through Digit9, Space, Tab, Enter, arrows, Shift, Ctrl and five mouse buttons are supported. Esc, F12 and Alt are reserved. On disable, the instance and all option values retire together. Check a live change, a rebound key and reset without resetting the level.

## Direct Unity scripts in the supervised player

The Direct build uses API 6 with a 256 MiB encoded revision limit and a 384 MiB aggregate package budget. A revision can declare up to ten distinct reusable model assets. There is no fixed mod count. Each compiled plugin has its own entry and lifecycle. Multiple readers can share a file. A replacement owns the whole file, including all methods. Declare indirect uses too. Changing the active Direct set stages a fresh level and reinstalls active plugins, which can reset mod-local state. Editor sessions exclude this loader.

During Install, call RegisterSpell(name, cast, cooldownSeconds) with an instance void callback. These spells use Spellbook.cs and fill available slots starting at 4. Use digits through 9 or Tab to cycle, then left click to cast. RegisterHud(textCallback) uses GameplayHud.cs and stacks a dynamic string row per registration. An empty string hides a row. GameplayHud draws the selected spell and extension rows with TextMeshProUGUI and the included Liberation Sans SDF font on a persistent, noninteractive canvas. Prefer TMP for custom game labels. These additions leave the registries available to other mods. Keep state and cleanup per instance, expose stable typed extension points and avoid direct links to other plugins. The protected manager is separate.

In-game menus, UI focus, display and sound settings, cursor visibility, lock, custom pointers and frame rate are modifiable. Provide keyboard navigation for panels. A centered physical cursor can still drive a virtual pointer through mouse delta. Use the same toggle to close. Leave Esc and F12 to recovery. Avoid consuming input while paused or unfocused. Restore temporary shared settings during teardown.

The global ModEntry class derives from ModLab.GameMod. Install receives an inactive root in a fresh copy of the level, with Player, View, Level and Surface populated. Own tracks new game objects and assets. Install geometry before the placement check. Use standard Unity callbacks for ongoing behavior. On disable Uninstall releases custom state, owned resources are destroyed and the level copy is retired. Restore changes to persistent components explicitly. A managed assembly remains loaded until the process exits.

The build generates virtual methods from eligible public methods in Assets/Gameplay. Override the supplied signatures or call base to keep the original behavior. For a complete replacement HandlesPlayer and HandlesSpells can suppress the corresponding default updates. Use Level.GetRootGameObjects and LevelItem keys for edits. Protect the player, manager, Esc, session and process lifetime.

## Gameplay replacement in the bounded profile

Ordinary public methods in Assets/Gameplay are discovered at build time. Each replacement is an edited copy with the same signature. One gameplay installation can patch multiple methods and include a world script. A prefix block runs before the original method and can change arguments. A postfix block gets the original result and returns the final value. Replace supplies a complete new body. The router maintains per-object, per-target state. All patches in this installation can share numerical and vector memory. Calls on existing objects are routed through the validated program. Unchanged code and other methods continue normally. On disable or error, fall back to the original body. Preserve shared instance fields. New fields belong to the mod and start at zero for each object on enable.

- PlayerMotion.Velocity returns world velocity in m/s once per active frame. move is the clamped world WASD vector. forward is horizontal facing, aim is the camera's unit direction, wallNormal is the nearby right, left or front wall normal or zero, aimPoint is the world ray hit or a point 60 m away. position is the player's feet. grounded already checks for nonpositive vertical motion. jump is the Space press edge. sprint is held Shift. dt is seconds. Preserve gravity, walking and jumping unless explicitly changed. Keep vertical in sync. Motion is capped at 65 m/s and collisions stay active.
- PropMotion.Acceleration returns additional world acceleration in m/s squared each physics step, limited to 100. Gravity remains active. position and velocity are for the current prop. playerPosition is at the feet. playerForward is the view direction. isCrate is true for the six orange cubes and false for the ball. dt is the physics step. Prefer held keys for fixed steps. Do not change unaffected props.
- CameraMotion.Roll returns camera bank in degrees, neutral 0, clamped to -45..45. CameraMotion.FieldOfView returns vertical FOV in degrees, neutral 72, clamped to 35..105. These run after player velocity and before the world script. Use right (horizontal player right) and wallNormal to identify a side wall. Camera inputs include the computed movement velocity, movement intent, pre-move grounded and sprint flags and dt. Camera patches can read a movement signal through shared memory, and keep a private float for smooth transitions. Aim, player rotation, UI and Esc stay under game control. Disable resets the view.
- None of these methods can create or directly access Unity objects. New mechanics may use helper methods, private numeric state, vector math, existing parameters, the gameplay clock and letter keys. Keep original inputs unless the request says otherwise. UI, Esc and external effects are unavailable.

API 5 manifests pin each target and mode, base source digest, argument and field counts, input/state dependencies, key reads and clock use. Apply loads the verified local gameplay.logic via an Addressables TextDataProvider. The manager stores installation and enabled state in its profile library. The execution engine accepts bounded numeric instructions only. It never loads generated assemblies. A failed call drops the program and uses the original method on that call.

**Check** · Apply a movement rule and verify the props still behave normally. Disable and move it to trash. Try a prop effect and verify walking, jumping and the ball remain unaffected. Pause, disable, re-enable and test offline.

## Additive object scripts

WorldScript.Tick is an independent script running in the gameplay slot. The game supplies feet, eye, horizontal forward and right, camera aim, ray hit point and normal, fire (left mouse press edge), grounded and dt. The script can read letter keys, time and its own fields. It never sees a Unity object. It returns 0 after collecting creation requests and optional deletion of its own objects. It runs after player movement. The same mod may include motion patches.

The same local Addressables payload contains the program and validated object recipes. The manifest shows additions, uses and all patched methods. WorldRuntime builds inactive templates using the game's URP surface, solid colliders and optional rigidbodies. Each World.Spawn call selects a recipe by index, center, Euler angles, velocity and spin. World.Clear removes only the active script's instances. Creation is queued until the script finishes. World.Create reserves a numbered slot on successful placement. World.Exists checks whether it is live. Use World.Destroy only on owned slots. Positions, contact normals, colors, scale and rigidbody state are accessible through copied values for owned slots and designated props. Body changes take effect immediately. Game-owned colliders outside these IDs can only be queried by raycast. Impact records recent contacts for 80 ms. Disabling restores prop configuration and appearance, leaving physical motion and position as gameplay consequences. OwnedObjects tracks lifetime and removal. Off-level, expired and excess instances are retired. Disable, trash, script failure or shutdown remove the owned instances and materials. Re-enabling starts fresh.

Recipes support cubes, spheres, capsules and cylinders, color, scale, mass, gravity, bounce and lifetime. Spawns inside colliders are skipped. Stationary, upright physics drops may stack up to six metres above their target when blocked by this mod's own objects. The upper bounds are 12 requests per tick, 20 creations per second after an initial burst and 64 simultaneous instances. Pause stops ticks, aging and physics. The base level, player, Esc and original props remain game-owned.

**Check** · Create a physics cube on an F press, hold F to verify it triggers once, and move to another open position before pressing again. Pause a falling object. Disable to remove it, enable for a fresh start and relaunch offline. Confirm the original orange crates are still present.

## Side step (legacy player only)

The lab.strafe revision 1 fixture uses input.q and movement.impulse. LogicPort starts the trusted interpreter, waits for readiness and sends a numbered Q event. One pending response is allowed. The host checks the sequence, limits and response age before applying motion. A response older than 250 ms is dropped. A stalled request exceeding 500 ms disables the mod. Disable also retires the process and clears residual motion. A manager pause invalidates the pending event. No mod may affect manager controls.

**Check** · Submit the test prompt, verify Q does nothing before Apply, then enable, disable and restore. Confirm that each accepted tap moves the player right once and that the same behavior works offline. Report any differences before expanding the runtime.

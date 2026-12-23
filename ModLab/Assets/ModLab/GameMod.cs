#if MODLAB_DIRECT && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object=UnityEngine.Object;

namespace ModLab
{
    // The build adds virtual copies of the public methods in Assets/Gameplay.
    // Calling base on an override executes the original body, without recursion.
    public abstract partial class GameMod : MonoBehaviour
    {
        internal static DirectGroup Active;
        internal static GameMod Route(string hook) => Active?.Find(hook);
        internal string Family;
        internal static bool ActionObserved;
        readonly Dictionary<string,string> values=new Dictionary<string,string>();
        Option[] options;
        internal void InitOptions(string[] raw) {
            options=Option.Parse(raw);
            Configure(Array.Empty<Adjustment>());
        }
        internal void Configure(Adjustment[] changes) {
            foreach(var o in options) {
                var change=Array.Find(changes,c=>c.family==Family && c.id==o.Id);
                values[o.Kind+"|"+o.Literal]=change!=null && o.Valid(change.value)?change.value:o.Default;
            }
        }
        public float Tune(string descriptor)=>float.Parse(values["Tune|"+descriptor],System.Globalization.CultureInfo.InvariantCulture);
        public bool Switch(string descriptor)=>values["Switch|"+descriptor]=="1";
        public string Choice(string descriptor)=>values["Choice|"+descriptor];
        public Color Tint(string descriptor) {
            ColorUtility.TryParseHtmlString("#"+values["Tint|"+descriptor],out var color);
            return color;
        }
        public bool Pressed(string descriptor)=>Bound(descriptor,true);
        public bool Held(string descriptor)=>Bound(descriptor,false);
        bool Bound(string descriptor,bool edge) {
            var key=values["Binding|"+descriptor];
            var mouse=UnityEngine.InputSystem.Mouse.current;
            UnityEngine.InputSystem.Controls.ButtonControl button;
            switch(key) {
                case "MouseLeft": button=mouse?.leftButton;break;
                case "MouseRight": button=mouse?.rightButton;break;
                case "MouseMiddle": button=mouse?.middleButton;break;
                case "MouseBack": button=mouse?.backButton;break;
                case "MouseForward": button=mouse?.forwardButton;break;
                default: button=UnityEngine.InputSystem.Keyboard.current?[Enum.Parse<UnityEngine.InputSystem.Key>(key)];break;
            }
            bool active=button!=null && (edge?button.wasPressedThisFrame:button.isPressed);
            if(active) ActionObserved=true;
            return active;
        }
        internal bool installing;
        internal readonly List<SpellExtension> spells=new List<SpellExtension>();
        internal readonly List<Func<string>> hud=new List<Func<string>>();

        public void RegisterSpell(string name,Action cast,float cooldown=.3f) {
            if(!installing || cast==null || string.IsNullOrWhiteSpace(name) || !(cooldown>=0))
                throw new InvalidOperationException("Register a named spell during Install.");
            spells.Add(new SpellExtension {key=Family+"/"+spells.Count,name=name,cast=cast,cooldown=cooldown});
        }
        public void RegisterHud(Func<string> text) {
            if(!installing || text==null) throw new InvalidOperationException("Register a HUD row during Install.");
            hud.Add(text);
        }
        internal readonly List<MaterialPass> finishes=new List<MaterialPass>();
        // One shared, private URP material per authored pixel shader in the revision.
        public Material Finish(int index)=>finishes[index].Surface;
        internal readonly Dictionary<string,GameObject> modelTemplates=new Dictionary<string,GameObject>();
        public GameObject Model(string id) {
            if(!installing || !modelTemplates.TryGetValue(id,out var source))
                throw new InvalidOperationException("Use a declared model id during Install.");
            return ModelAsset.Spawn(source,transform,id);
        }
        internal readonly List<ViewPass> passes=new List<ViewPass>();
        internal RayScene geometry;
        long graphicsBytes;
        internal void ReserveGraphics(long bytes) {
            // Leave room for the base game, swap chain and the currently active revision.
            long budget=(long)Math.Max(1024,SystemInfo.graphicsMemorySize)*1024*1024/3;
            if(bytes>budget-graphicsBytes) throw new InvalidOperationException("GPU memory budget exceeded. Reduce map or field resolution.");
            graphicsBytes+=bytes;
        }
        // Simulation access remains scoped to this entry's reviewed view passes.
        public void SetFieldStep(int index,Vector3Int resolution,int phases,int steps,float stepSeconds) =>
            passes[index].SetStep(resolution,phases,steps,stepSeconds);
        public void SetFieldParameter(int index,int slot,Vector4 value) => passes[index].SetParameter(slot,value);
        // 0 = field only, 1 = Super Resolution, 2 = Ray Reconstruction. The
        // result describes the last render. No native objects cross this API.
        public int SetReconstruction(int index,int mode,int width,int height,Vector2 jitter,bool reset) =>
            passes[index].SetReconstruction(mode,width,height,jitter,reset);
        // Opt-in RTXPT on an existing trace view. 1 submitted, 0 pending/off, -1 unavailable.
        public int SetRTXPT(int index,bool enabled,float roughness,float metallic,float skyIntensity) =>
            passes[index].SetRTXPT(enabled,roughness,metallic,skyIntensity);
        public bool ReadFieldStats(int index,int[] counters,out Vector2 milliseconds) =>
            passes[index].ReadStats(counters,out milliseconds);
        public void SetPassParameters(int index,Vector4 control,Vector4 tint) {
            passes[index].parameters=(control,tint);
        }
        public Vector4 ViewControl {get;set;}
        public Vector4 ViewTint {get;set;}=Vector4.one;
        public void RefreshRayScene() { if(geometry!=null) geometry.dirty=true; }
        // Managed URP passes belong to this instance, independent of shared renderer assets.
        readonly List<ScriptableRenderPass> renderPasses=new List<ScriptableRenderPass>();
        public void RegisterRenderPass(ScriptableRenderPass pass) {
            if(!installing || pass==null || renderPasses.Contains(pass))
                throw new InvalidOperationException("Register a new render pass once during Install.");
            if(renderPasses.Count==0) RenderPipelineManager.beginCameraRendering+=Enqueue;
            renderPasses.Add(pass);
        }
        void Enqueue(ScriptableRenderContext context,Camera camera) {
            if(!this || !isActiveAndEnabled || Active==null || camera!=View) return;
            var renderer=camera.GetUniversalAdditionalCameraData().scriptableRenderer;
            foreach(var pass in renderPasses) renderer.EnqueuePass(pass);
        }
        internal SceneLighting lighting;
        UniversalRenderPipelineAsset scenePipeline;
        // Lazy copy for this level. Never edit the shared renderer asset in place.
        public UniversalRenderPipelineAsset ScenePipeline {
            get {
                if(!scenePipeline) {
                    if(!installing) throw new InvalidOperationException("Acquire the level pipeline in Install.");
                    scenePipeline=Own(Instantiate((UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline));
                    QualitySettings.renderPipeline=scenePipeline;
                }
                return scenePipeline;
            }
        }
        public void EnableRealtimeGI(float strength=1f) {
            if(!installing || !float.IsFinite(strength)) throw new InvalidOperationException("Enable GI in Install.");
            lighting=new SceneLighting(strength);
        }
        // Stage probes on the inactive mod root so their first capture sees the
        // complete installation. The returned probe exposes all runtime settings.
        public ReflectionProbe CreateReflectionProbe(Vector3 position,Vector3 size,int resolution=256) {
            if(!installing || !Mathf.IsPowerOfTwo(resolution) || resolution<16 ||
               resolution>SystemInfo.maxCubemapSize || !(size.x>0 && size.y>0 && size.z>0))
                throw new InvalidOperationException("Use a positive probe volume and supported power-of-two resolution in Install.");
            ReserveGraphics(6L*resolution*resolution*24);
            var root=Own(new GameObject("Scene reflections"));
            root.transform.position=position;
            var probe=root.AddComponent<ReflectionProbe>();
            probe.mode=ReflectionProbeMode.Realtime;
            probe.refreshMode=ReflectionProbeRefreshMode.OnAwake;
            probe.timeSlicingMode=ReflectionProbeTimeSlicingMode.AllFacesAtOnce;
            probe.size=size;
            probe.resolution=resolution;
            probe.boxProjection=true;
            probe.hdr=true;
            QualitySettings.realtimeReflectionProbes=true;
            return probe;
        }
        public bool AdaptiveProbesLoaded => ProbeReferenceVolume.instance.isInitialized &&
            ProbeReferenceVolume.instance.DataHasBeenLoaded();
        public ProbeVolumesOptions SceneProbes => SceneOverride<ProbeVolumesOptions>();
        VolumeProfile profile;
        // Create each override once. Keep values inherited until the author calls
        // Override on individual parameters. Never edit a copied scene's shared profile.
        public T SceneOverride<T>() where T:VolumeComponent {
            if(!profile) {
                if(!installing) throw new InvalidOperationException("Acquire the scene volume during Install.");
                var volume=Own(new GameObject("Scene lighting overrides")).AddComponent<Volume>();
                volume.isGlobal=true;
                volume.priority=100;
                volume.sharedProfile=profile=Own(ScriptableObject.CreateInstance<VolumeProfile>());
            }
            if(profile.TryGet<T>(out var existing)) return existing;
            if(!installing) throw new InvalidOperationException("Add volume overrides during Install.");
            return Own(profile.Add<T>(false));
        }
        public CharacterController Player {get;internal set;}
        public Camera View {get;internal set;}
        public Scene Level {get;internal set;}
        public Material Surface {get;internal set;}
        public virtual bool HandlesPlayer => false;
        public virtual bool HandlesSpells => false;
        public abstract void Install();
        public virtual void Uninstall() {}
        readonly List<Object> resources=new List<Object>();
        public T Own<T>(T value) where T:Object {
            if(value is GameObject go) go.transform.SetParent(transform,true);
            else resources.Add(value);
            return value;
        }
        internal void Release() {
            hud.Clear();spells.Clear();
            try { Uninstall(); } catch(Exception e) { Debug.LogException(e); }
            RenderPipelineManager.beginCameraRendering-=Enqueue;
            foreach(var pass in renderPasses) {
                try { (pass as IDisposable)?.Dispose(); } catch(Exception e) { Debug.LogException(e); }
            }
            renderPasses.Clear();
            foreach(var view in passes) view.Dispose();
            passes.Clear();
            foreach(var pass in finishes) pass.Dispose();
            finishes.Clear();
            gameObject.SetActive(false);
            foreach(var item in resources) if(item) Destroy(item);
            Destroy(gameObject);
        }
    }

    internal sealed class SpellExtension
    {
        internal string key,name;
        internal Action cast;
        internal float cooldown;
    }

    internal sealed class DirectGroup
    {
        readonly List<DirectInstance> instances=new List<DirectInstance>();
        readonly Dictionary<string,GameMod> routes=new Dictionary<string,GameMod>();
        internal bool HandlesPlayer {get;private set;}
        internal bool HandlesSpells {get;private set;}
        internal readonly List<SpellExtension> Spells=new List<SpellExtension>();
        internal DirectInstance.SharedState Baseline=>instances[0].Baseline;
        internal GameMod Find(string hook)=>routes.TryGetValue(hook,out var mod)?mod:null;
        internal void Add(Manifest data,Transform eye,Scene level) {
            var instance=new DirectInstance(data,eye,level);
            instances.Add(instance);
            var script=instance.Script;
            foreach(var method in script.GetType().GetMethods()) {
                // Only generated gameplay methods are exclusive. Install and Uninstall run per mod.
                if(!GameMod.GameplayHooks.Contains(method.Name) || method.DeclaringType==typeof(GameMod) || !method.IsVirtual ||
                    method.GetBaseDefinition().DeclaringType!=typeof(GameMod)) continue;
                if(!routes.TryAdd(method.Name,script)) throw new InvalidOperationException("Duplicate override "+method.Name);
            }
            HandlesPlayer|=script.HandlesPlayer;
            HandlesSpells|=script.HandlesSpells;
            Spells.AddRange(script.spells);
        }
        internal void TickLighting() {
            foreach(var item in instances) {
                var script=item.Script;
                foreach(var pass in script.finishes) pass.Tick();
                script.lighting?.Tick(script.Level,script.View.transform.position);
            }
        }
        internal void DrawHud(GameplayHud panel) {
            foreach(var item in instances) foreach(var text in item.Script.hud) panel.Line(text());
        }
        internal void Configure(Adjustment[] changes) {
            foreach(var item in instances)item.Script.Configure(changes);
        }
        internal void Start()=>GameMod.Active=this;
        internal void Dispose() {
            if(GameMod.Active==this) GameMod.Active=null;
            for(int i=instances.Count-1;i>=0;i--) instances[i].Dispose();
            instances.Clear();routes.Clear();Spells.Clear();
        }
    }

    internal sealed class DirectInstance
    {
        static readonly Dictionary<string,Type> types=new Dictionary<string,Type>();
        internal readonly GameMod Script;
        internal sealed class SharedState
        {
            readonly SceneQuality quality=new SceneQuality();
            readonly Transform view;
            readonly Camera lens;
            readonly CharacterController player;
            readonly Vector3 gravity=Physics.gravity;
            readonly float step=Time.fixedDeltaTime;
            readonly Vector3 cameraPosition,center;
            readonly Quaternion cameraRotation;
            readonly float near,far,height,radius,fov;
            readonly bool cameraEnabled,controllerEnabled;
            public SharedState(Transform eye) {
                view=eye;cameraPosition=view.localPosition;cameraRotation=view.localRotation;
                lens=view.GetComponent<Camera>();near=lens.nearClipPlane;far=lens.farClipPlane;
                fov=lens.fieldOfView;cameraEnabled=lens.enabled;
                player=view.GetComponentInParent<CharacterController>(true);
                center=player.center;height=player.height;radius=player.radius;controllerEnabled=player.enabled;
            }
            public void Restore() {
                quality.Restore();
                Physics.gravity=gravity;Time.fixedDeltaTime=step;
                if(view) {view.localPosition=cameraPosition;view.localRotation=cameraRotation;}
                if(lens) {lens.nearClipPlane=near;lens.farClipPlane=far;lens.fieldOfView=fov;lens.enabled=cameraEnabled;}
                if(player) {player.center=center;player.height=height;player.radius=radius;player.enabled=controllerEnabled;}
            }
        }
        internal readonly SharedState Baseline;
        readonly Color ambient=RenderSettings.ambientLight;
        readonly Material sky=RenderSettings.skybox;
        readonly bool fog=RenderSettings.fog;
        readonly Color fogColor=RenderSettings.fogColor;
        readonly float fogDensity=RenderSettings.fogDensity;
        internal DirectInstance(Manifest data,Transform eye,Scene level) {
            if(!types.TryGetValue(data.logicHash,out var type)) {
                var assembly=System.Reflection.Assembly.Load(data.assembly);
                type=assembly.GetType("ModEntry",true);
                if(!typeof(GameMod).IsAssignableFrom(type) || type.IsAbstract)
                    throw new InvalidOperationException("Missing mod entry point.");
                types.Add(data.logicHash,type);
            }
            Baseline=new SharedState(eye);
            var root=new GameObject("Local mod · "+data.title);
            SceneManager.MoveGameObjectToScene(root,level);
            root.SetActive(false);
            try {
                Script=(GameMod)root.AddComponent(type);
                if(!Script) throw new InvalidOperationException("Cannot attach script.");
                Script.Level=level;Script.View=eye.GetComponent<Camera>();Script.Player=eye.GetComponentInParent<CharacterController>(true);
                Script.Surface=Script.Own(new Material(Resources.Load<Material>("LabSurface")));
                Script.Family=data.Identity();
                Script.InitOptions(data.settings);
                for(int i=0;i<(data.modelIds?.Length??0);i++) {
                    string id=data.modelIds[i];
                    var template=ModelAsset.Load(data.modelData[i],id,root.transform,Script.Surface,
                        item=>Script.Own(item),Script.ReserveGraphics);
                    template.name="Template "+id;
                    template.SetActive(false);
                    Script.modelTemplates.Add(id,template);
                }
                for(int i=0;i<(data.animated?.Length??0);i++)
                    Script.finishes.Add(new MaterialPass(Script,data.shaders[i],data.images[i],data.animated[i],data.resolutions[i]));
                foreach(var effect in data.views) Script.passes.Add(new ViewPass(Script,effect,data.AddsScene));
                Script.installing=true;
                try { Script.Install(); } finally { Script.installing=false; }
                // Include the proposed level's colliders in the placement check.
                root.SetActive(true);
            } catch {
                if(Script) Dispose(); else Object.Destroy(root);
                throw;
            }
        }
        internal void Dispose() {
            if(Script) Script.Release();
            Baseline.Restore();
            RenderSettings.skybox=sky;RenderSettings.ambientLight=ambient;
            RenderSettings.fog=fog;RenderSettings.fogColor=fogColor;RenderSettings.fogDensity=fogDensity;
        }
    }
}
#endif

#if MODLAB_DIRECT && !UNITY_EDITOR
using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ModLab
{
    // The camera and render targets are owned by trusted code. Generated code
    // supplies reviewed GPU programs and bounded per-instance parameter data.
    internal sealed class ViewPass : ScriptableRenderPass, IDisposable
    {
        [DllImport("ModLabMaterials")] static extern IntPtr CreateView2(IntPtr[] maps,byte[] shader,int length,int[] size,Vector4[] nodes,int count);
        [DllImport("ModLabMaterials")] static extern IntPtr CreateFieldView(IntPtr[] maps,byte[] shader,int length,int[] size,Vector4[] nodes,int count);
        [DllImport("ModLabMaterials")] static extern IntPtr QueueFieldView(IntPtr pass,Vector4[] uniforms);
        [DllImport("ModLabMaterials")] static extern IntPtr QueueReconstruction(IntPtr pass,Vector4[] uniforms,Vector4[] settings);
        [DllImport("ModLabMaterials")] static extern int ReconstructionStatus(IntPtr pass);
        [DllImport("ModLabMaterials")] static extern int RTXPTStatus(IntPtr pass);
        [DllImport("ModLabMaterials")] static extern int PollFieldStats(IntPtr pass,[Out] int[] counters,out Vector2 milliseconds);
        [DllImport("ModLabMaterials")] static extern void ReleaseView(IntPtr pass);
        [DllImport("ModLabMaterials")] static extern IntPtr QueueView(IntPtr pass,Vector4[] uniforms);
        [DllImport("ModLabMaterials")] static extern IntPtr ViewCallback();

        readonly GameMod owner;
        readonly CameraEffect config;
        internal (Vector4 control,Vector4 tint)? parameters;
        int revision;
        readonly Material copy;
        // 0..5 original frame, 6..8 camera rays, 9..10 solver state, 11..26 user parameters.
        readonly Vector4[] uniforms=new Vector4[27];
        readonly Vector4[] reconstruction=new Vector4[10];
        internal static int reconstructionEvidence;
        Vector3 rtxpt;
        internal int SetRTXPT(bool enabled,float roughness,float metallic,float skyIntensity) {
            if(closed || Environment.CurrentManagedThreadId!=mainThread)throw new InvalidOperationException("Inactive view or wrong thread.");
            if(!enabled){rtxpt=Vector3.zero;return 0;}
            if(!config.trace || config.bounces<1 || Graph(config) || SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D12)return -1;
            if(!(roughness>=0 && roughness<=1 && metallic>=0 && metallic<=1 && skyIntensity>=0 && skyIntensity<=16))
                throw new ArgumentOutOfRangeException("Invalid RTXPT material or sky intensity.");
            rtxpt=new Vector3(Mathf.Max(.025f,roughness),metallic,skyIntensity);
            return handle==IntPtr.Zero?0:RTXPTStatus(handle);
        }
        long reservedReconstruction;
        bool submitted;
        int reconstructionState;
        internal int SetReconstruction(int mode,int w,int h,Vector2 jitter,bool reset) {
            CheckField();
            if(mode==0) {
                reconstruction[0]=Vector4.zero;
                reconstructionState=0;
                return 0;
            }
            if(mode<1 || mode>2 || !(Mathf.Abs(jitter.x)<=1 && Mathf.Abs(jitter.y)<=1))
                throw new ArgumentOutOfRangeException("Invalid reconstruction mode or jitter.");
            if(!Fits(w,h,owner.View.pixelWidth/config.divisor,owner.View.pixelHeight/config.divisor) ||
                SystemInfo.graphicsDeviceVendorID!=0x10de || !supportedBuild) {
                reconstruction[0]=Vector4.zero;
                return -1;
            }
            reconstruction[0]=new Vector4(mode,w,h,reset || reconstruction[0].w>0 ? 1:0);
            reconstruction[1]=jitter;
            return reconstructionState;
        }
#if MODLAB_PRISM
        static readonly bool supportedBuild=true;
#else
        static readonly bool supportedBuild=false;
#endif
        bool Fits(int w,int h,int targetW,int targetH) =>
            w>=128 && h>=72 && w<=targetW && h<=targetH && targetW<=4096 && targetH<=4096 &&
            (long)targetW*targetH<=8847360 && (long)w*h<=(long)activeSize.x*activeSize.y*activeSize.z;
        IntPtr QueueExtended() {
            var settings=reconstruction[0];
            if(submitted) {
                reconstructionState=ReconstructionStatus(handle);
                if(reconstructionState==1 || reconstructionState==2) reconstructionEvidence|=reconstructionState;
                else if(reconstructionState<0) reconstructionEvidence|=4;
            }
            submitted=settings.x>0 && Fits((int)settings.y,(int)settings.z,width,height);
            if(!submitted) return QueueFieldView(handle,uniforms);
            // Charge the high-water mark for guides, output and NGX working space.
            long cost=48L*(int)settings.y*(int)settings.z+32L*width*height+256L*1024*1024;
            if(cost>reservedReconstruction) {
                owner.ReserveGraphics(cost-reservedReconstruction);
                reservedReconstruction=cost;
            }
            var camera=owner.View;
            var view=camera.worldToCameraMatrix;
            view.SetRow(2,-view.GetRow(2));
            var projection=camera.nonJitteredProjectionMatrix;
            float a=camera.farClipPlane/(camera.farClipPlane-camera.nearClipPlane);
            projection.SetRow(2,new Vector4(0,0,a,-a*camera.nearClipPlane));
            projection.SetRow(3,new Vector4(0,0,1,0));
            reconstruction[1].z=Mathf.Clamp(Time.unscaledDeltaTime*1000f,1f,250f);
            for(int i=0;i<4;i++) {
                reconstruction[2+i]=view.GetColumn(i);
                reconstruction[6+i]=projection.GetColumn(i);
            }
            var packet=QueueReconstruction(handle,uniforms,reconstruction);
            reconstruction[0].w=0;
            return packet;
        }
        readonly int mainThread=Environment.CurrentManagedThreadId;
        Vector3Int activeSize,allocated;
        void CheckField() {
            if(!config.extended || closed || Environment.CurrentManagedThreadId!=mainThread)
                throw new InvalidOperationException("Use an extended field on the main thread.");
        }
        internal void SetStep(Vector3Int size,int phases,int steps,float seconds) {
            CheckField();
            if(size.x<1 || size.y<1 || size.z<1 || size.x>config.size[0] || size.y>config.size[1] ||
                size.z>config.size[2] || steps<1 || steps>4 || phases<2 || phases>config.phases/steps ||
                !(seconds>=0 && seconds<=1f/30f))
                throw new ArgumentOutOfRangeException("Use the signed field dimensions and phase budget.");
            activeSize=size;
            uniforms[10]=new Vector4(0,steps,phases,seconds);
        }
        internal void SetParameter(int slot,Vector4 value) {
            CheckField();
            if((uint)slot>=16 || !float.IsFinite(value.sqrMagnitude)) throw new ArgumentOutOfRangeException(nameof(slot));
            uniforms[11+slot]=value;
        }
        internal bool ReadStats(int[] counters,out Vector2 milliseconds) {
            CheckField();
            if(counters==null || counters.Length!=64) throw new ArgumentException("Supply 64 integers.");
            milliseconds=Vector2.zero;
            return handle!=IntPtr.Zero && PollFieldStats(handle,counters,out milliseconds)!=0;
        }
        readonly RayScene geometry;
        RTHandle scene,rays,effect;
        IntPtr handle;
        int width,height;
        bool closed;
        // STR1 follows the signed pixel program. Validate capacities before reserving
        // resources, even when a mod starts on a smaller live surface grid.
        static long Storage(CameraEffect view) {
            long cells=(long)view.size[0]*view.size[1]*view.size[2];
            var bytes=view.shader;
            int p=BitConverter.ToInt32(bytes,24);
            if(view.extended && p>=32 && p<=bytes.Length-16 && BitConverter.ToUInt32(bytes,p)==0x31525453) {
                uint n=BitConverter.ToUInt32(bytes,p+4),bins=BitConverter.ToUInt32(bytes,p+8),sprites=BitConverter.ToUInt32(bytes,p+12);
                if(n<1 || n>2097152 || bins<1 || bins>262144 || sprites>1048576 || cells>8388480)
                    throw new InvalidOperationException("Invalid stream allocation.");
                return 140L*n+8L*bins+2052+32L*sprites+16L*cells;
            }
            return cells*(view.extended?160L:view.phases>1?64L:16L);
        }
        // GPU1 scales structured buffers with the active grid and render targets
        // with the camera. Reserve the live allocation before creating the pass.
        static bool Graph(CameraEffect view) {
            var bytes=view.shader;
            if(!view.extended || bytes.Length<32)return false;
            int p=BitConverter.ToInt32(bytes,24);
            return p>=32 && p<=bytes.Length-12 && BitConverter.ToUInt32(bytes,p)==0x31555047;
        }
        long graphBytes;
        long GraphStorage(int w,int h) {
            var bytes=config.shader;
            int p=BitConverter.ToInt32(bytes,24);
            uint count=BitConverter.ToUInt32(bytes,p+4);
            if(count>64 || bytes.Length-p<12+count*20)throw new InvalidOperationException("Invalid GPU resources.");
            long Dim(uint d) {
                uint div=d&0xffffff;
                if(div==0)throw new InvalidOperationException("Invalid GPU dimension.");
                return (d>>24) switch {
                    0=>div,1=>(2L*activeSize.x*activeSize.y*activeSize.z+div-1)/div,
                    2=>((long)w+div-1)/div,3=>((long)h+div-1)/div,
                    _=>throw new InvalidOperationException("Unknown GPU dimension.")
                };
            }
            long total=0;
            for(int i=p+12;count-->0;i+=20) {
                uint kind=BitConverter.ToUInt32(bytes,i),format=BitConverter.ToUInt32(bytes,i+4);
                long stride=kind<3?format:format switch {1=>4,2=>8,3=>16,4=>2,5=>4,6=>8,_=>throw new InvalidOperationException("Unknown GPU format.")};
                total=checked(total+stride*Dim(BitConverter.ToUInt32(bytes,i+8))*Dim(BitConverter.ToUInt32(bytes,i+12))*Dim(BitConverter.ToUInt32(bytes,i+16)));
            }
            return total;
        }
        readonly bool rtxScene;
        long sceneBytes;
        internal ViewPass(GameMod script,CameraEffect data,bool addedScene) {
            if(!MaterialPass.Supported) throw new NotSupportedException("Direct3D 12 or 11 required.");
            owner=script;config=data;
            int offset=BitConverter.ToInt32(data.shader,24);
            rtxScene=data.extended && offset>=32 && offset<=data.shader.Length-16 && BitConverter.ToUInt32(data.shader,offset)==0x32585452;
            if(rtxScene && (!addedScene || data.trace || data.bounces!=0 || SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D12))
                throw new NotSupportedException("RTXPT requires an added scene with a private DX12 inline ray tracing view.");
            renderPassEvent=data.stage switch {
                "opaque"=>RenderPassEvent.AfterRenderingOpaques,
                "sky"=>RenderPassEvent.AfterRenderingSkybox,
                "transparent"=>RenderPassEvent.AfterRenderingTransparents,
                "post"=>RenderPassEvent.AfterRenderingPostProcessing,
                _=>RenderPassEvent.BeforeRenderingPostProcessing
            };
            requiresIntermediateTexture=true;
            ConfigureInput(ScriptableRenderPassInput.Depth);
            copy=owner.Own(new Material(Resources.Load<Shader>("ModView")));
            if(data.trace) geometry=owner.geometry??=new RayScene(owner);
            if(!Graph(data) && !rtxScene)owner.ReserveGraphics(Storage(data));
            activeSize=new Vector3Int(data.size[0],data.size[1],data.size[2]);
            uniforms[10]=new Vector4(0,1,data.phases,1f/60f);
            // Extended fields may select a smaller active grid at installation.
            try { if(!data.extended) Prepare(true); } catch { Dispose();throw; }
            RenderPipelineManager.beginCameraRendering+=Begin;
        }
        void Prepare(bool initial) {
            var camera=owner.View;
            float scale=1f/config.divisor;
            int w=Mathf.Max(16,Mathf.RoundToInt(camera.pixelWidth*scale)),h=Mathf.Max(16,Mathf.RoundToInt(camera.pixelHeight*scale));
            if(!initial && geometry!=null && geometry.dirty) geometry.Build(owner.Level);
            if(activeSize==allocated && w==width && h==height && revision==(geometry?.revision??0) && handle!=IntPtr.Zero) return;
            if(Graph(config)) {
                long next=GraphStorage(w,h);
                owner.ReserveGraphics(next-graphBytes);graphBytes=next;
            }
            if(rtxScene) {
                long pixels=(long)activeSize.x*activeSize.y*activeSize.z;
                if(pixels>8388608)throw new InvalidOperationException("RTXPT view exceeds the input budget.");
                long next=pixels*256+96L*1024*1024;
                owner.ReserveGraphics(next-sceneBytes);sceneBytes=next;
            }
            owner.ReserveGraphics(28L*((long)w*h-(long)width*height));
            revision=geometry?.revision??0;
            if(handle!=IntPtr.Zero) { ReleaseView(handle);handle=IntPtr.Zero; }
            submitted=false;reconstructionState=0;
            if(w!=width || h!=height) {
                FreeTargets();width=w;height=h;
                RTHandle Target(string label)=>RTHandles.Alloc(w,h,colorFormat:GraphicsFormat.R16G16B16A16_SFloat,
                    filterMode:FilterMode.Bilinear,wrapMode:TextureWrapMode.Clamp,name:label);
                scene=Target("Mod color");rays=Target("Mod rays");effect=Target("Mod effect");
            }
            var maps=new[]{scene.rt.GetNativeTexturePtr(),rays.rt.GetNativeTexturePtr(),effect.rt.GetNativeTexturePtr(),
                geometry==null?IntPtr.Zero:geometry.Data.GetNativeTexturePtr()};
            allocated=activeSize;
            uniforms[9]=new Vector4(activeSize.x,activeSize.y,activeSize.z,0);
            var dims=new[]{activeSize.x,activeSize.y,activeSize.z,config.phases,config.bounces};
            Vector4[] nodes=config.bounces>0?geometry.Nodes:null;
            int count=config.bounces>0?geometry.Count:0;
            handle=config.extended?CreateFieldView(maps,config.shader,config.shader.Length,dims,nodes,count):
                CreateView2(maps,config.shader,config.shader.Length,dims,nodes,count);
            if(handle==IntPtr.Zero) throw new InvalidOperationException(rtxScene?
                "Could not initialize RTXPT. Check DXR 1.1, Shader Model 6.6 and GPU memory.":"Could not initialize the custom view pass.");
        }
        void Begin(ScriptableRenderContext context,Camera camera) {
            if(closed || owner==null || !owner.isActiveAndEnabled || camera!=owner.View || GameMod.Active==null) return;
            Prepare(false);
            camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(this);
        }
        sealed class Frame {
            public ViewPass pass;
            public Vector3 direction;
            public Color light;
            public TextureHandle color,depth;
        }
        public override void RecordRenderGraph(RenderGraph graph,ContextContainer frameData) {
            var resources=frameData.Get<UniversalResourceData>();
            if(closed || !resources.cameraDepthTexture.IsValid() || resources.isActiveTargetBackBuffer) return;
            // RenderGraph defaults to embedding the absolute build workspace in the player.
            using(var builder=graph.AddUnsafePass<Frame>("Mod Lab view",out var frame,file:"ViewPass.cs")) {
                frame.pass=this;frame.color=resources.activeColorTexture;frame.depth=resources.cameraDepthTexture;
                var lighting=frameData.Get<UniversalLightData>();
                if(lighting.mainLightIndex>=0) {
                    var main=lighting.visibleLights[lighting.mainLightIndex];
                    frame.direction=-main.localToWorldMatrix.GetColumn(2);
                    frame.light=main.finalColor;
                } else {
                    frame.direction=Vector3.up;
                    frame.light=Color.black;
                }
                builder.UseTexture(frame.color,AccessFlags.ReadWrite);
                builder.UseTexture(frame.depth,AccessFlags.Read);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (Frame f,UnsafeGraphContext ctx)=>{
                    if(!f.pass.closed) f.pass.Render(CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd),f.color,f.depth,f.direction,f.light);
                });
            }
        }
        void Render(CommandBuffer cmd,RTHandle color,RTHandle depth,Vector3 direction,Color light) {
            Vector3 position=owner.View.transform.position;
            uniforms[0]=new Vector4(Time.time,1f/width,1f/height,geometry?.Count??0);
            uniforms[1]=new Vector4(position.x,position.y,position.z,Mathf.Clamp(Time.deltaTime,0f,1f/30f));
            uniforms[2]=direction;uniforms[3]=light;uniforms[4]=parameters?.control??owner.ViewControl;uniforms[5]=parameters?.tint??owner.ViewTint;
            if(config.bounces>0 || Graph(config)) {
                Vector3 Ray(float x,float y)=>owner.View.ViewportPointToRay(new Vector3(x,y,0)).direction;
                uniforms[6]=Ray(0,1);uniforms[7]=Ray(1,1)-Ray(0,1);uniforms[8]=Ray(0,0)-Ray(0,1);
                if(rtxpt.x>0) {
                    if(RTXPTStatus(handle)==1)reconstructionEvidence|=16;
                    uniforms[6].w=rtxpt.x;uniforms[7].w=rtxpt.y;uniforms[8].w=rtxpt.z;
                }
            }
            cmd.SetGlobalTexture("_ModDepth",depth.nameID);
            Blitter.BlitCameraTexture(cmd,color,scene,copy,0);
            Blitter.BlitCameraTexture(cmd,color,rays,copy,1);
            cmd.SetRenderTarget(effect.nameID);
            var packet=config.extended?QueueExtended():QueueView(handle,uniforms);
            if(packet==IntPtr.Zero) throw new InvalidOperationException("View pass allocation failed.");
            MaterialPass.Submit(cmd,ViewCallback(),packet);
            Blitter.BlitCameraTexture(cmd,effect,color,RenderBufferLoadAction.Load,RenderBufferStoreAction.Store,copy,2);
        }
        void FreeTargets() {scene?.Release();rays?.Release();effect?.Release();scene=rays=effect=null;}
        public void Dispose() {
            closed=true;
            RenderPipelineManager.beginCameraRendering-=Begin;
            if(handle!=IntPtr.Zero) ReleaseView(handle);
            handle=IntPtr.Zero;
            FreeTargets();
        }
    }
}
#endif

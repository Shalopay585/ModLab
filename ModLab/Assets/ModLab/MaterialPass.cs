#if MODLAB_DIRECT && !UNITY_EDITOR
using System;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;

namespace ModLab
{
    internal sealed class MaterialPass : IDisposable
    {
        [DllImport("ModLabMaterials")] static extern IntPtr CreatePass(IntPtr[] maps,byte[] shader,int length);
        [DllImport("ModLabMaterials")] static extern void ReleasePass(IntPtr pass);
        [DllImport("ModLabMaterials")] static extern IntPtr QueuePass(IntPtr pass,float seconds);
        [DllImport("ModLabMaterials")] static extern IntPtr RenderCallback();
        [DllImport("ModLabMaterials")] static extern int SubmissionEvent();

        internal static bool Supported=>SystemInfo.graphicsDeviceType==GraphicsDeviceType.Direct3D11 ||
            (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Direct3D12 && SubmissionEvent()>0);
        internal static void Submit(CommandBuffer commands,IntPtr callback,IntPtr packet) {
            int submission=SystemInfo.graphicsDeviceType==GraphicsDeviceType.Direct3D12?SubmissionEvent():0;
            if(submission>0)commands.IssuePluginEventAndData(callback,submission-1,packet);
            commands.IssuePluginEventAndData(callback,submission,packet);
        }

        readonly RenderTexture[] maps=new RenderTexture[6];
        readonly bool animated;
        IntPtr handle;
        float next;
        internal readonly Material Surface;
        internal MaterialPass(GameMod owner,byte[] shader,byte[] image,bool animate,int size) {
            if(!Supported || SystemInfo.supportedRenderTargetCount<5)
                throw new NotSupportedException("Material shaders require Direct3D 12 or 11 with five render targets.");
            animated=animate;
            if(size>SystemInfo.maxTextureSize) throw new InvalidOperationException("Unsupported material resolution.");
            owner.ReserveGraphics(32L*size*size);
            for(int i=0;i<maps.Length;i++) {
                var rt=maps[i]=owner.Own(new RenderTexture(size,size,0,GraphicsFormat.R8G8B8A8_UNorm) {
                    name="Mod material "+i,useMipMap=i>0,autoGenerateMips=false,
                    wrapMode=TextureWrapMode.Repeat,filterMode=FilterMode.Trilinear,anisoLevel=4
                });
                if(!rt.Create()) throw new InvalidOperationException("Cannot allocate material maps.");
            }
            var prior=RenderTexture.active;
            Texture2D input=null;
            try {
                if(image.Length!=0) {
                    input=new Texture2D(2,2,TextureFormat.RGBA32,false,false);
                    if(!input.LoadImage(image,true)) throw new InvalidOperationException("Could not decode albedo.");
                    Graphics.Blit(input,maps[0]);
                } else Graphics.Blit(Texture2D.whiteTexture,maps[0]);
            } finally {
                RenderTexture.active=prior;
                if(input) UnityEngine.Object.Destroy(input);
            }
            Surface=owner.Own(new Material(Resources.Load<Material>("ModPBR")));
            Surface.SetTexture("_BaseMap",maps[1]);
            Surface.SetTexture("_BumpMap",maps[2]);
            Surface.SetTexture("_MetallicGlossMap",maps[3]);
            Surface.SetTexture("_OcclusionMap",maps[3]);
            Surface.SetTexture("_ParallaxMap",maps[4]);
            Surface.SetTexture("_EmissionMap",maps[5]);
            handle=CreatePass(maps.Select(t=>t.GetNativeTexturePtr()).ToArray(),shader,shader.Length);
            if(handle==IntPtr.Zero) throw new InvalidOperationException("Material shader initialization failed.");
            try { Draw(); } catch { Dispose(); throw; }
        }
        void Draw() {
            var callback=RenderCallback();
            var packet=QueuePass(handle,Time.time);
            if(packet==IntPtr.Zero) throw new InvalidOperationException("Material draw allocation failed.");
            using(var command=new CommandBuffer()) {
                Submit(command,callback,packet);
                Graphics.ExecuteCommandBuffer(command);
            }
            for(int i=1;i<maps.Length;i++) maps[i].GenerateMips();
            next=Time.time+1f/30;
        }
        internal void Tick() { if(animated && Time.time>=next) Draw(); }
        public void Dispose() {
            if(handle!=IntPtr.Zero) ReleasePass(handle);
            handle=IntPtr.Zero;
        }
    }
}
#endif

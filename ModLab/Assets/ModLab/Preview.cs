#if MODLAB_DIRECT && !UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace ModLab
{
    public sealed partial class LiveSession
    {
        // Only the separate AppContainer renderer has this immutable request.
        // Read back this camera's color target. No desktop or player screenshots.
        const int Width=768, Height=432;
        async Task Preview() {
            Time.timeScale=0;
            AudioListener.pause=true;
            Application.runInBackground=true;
            Time.captureDeltaTime=1f/30f;
            await Prepare();
            var camera=player.View.GetComponent<Camera>();
            var target=new RenderTexture(Width,Height,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
            if(!target.Create()) throw new InvalidOperationException("No camera target.");
            camera.targetTexture=target;
            var request=File.ReadAllBytes(Path.Combine(Application.dataPath,"..","preview.bin"));
            var frames=new byte[request.Length-8];
            Buffer.BlockCopy(request,8,frames,0,frames.Length);
            // The preview must never respond to the owner's physical inputs.
            foreach(var device in InputSystem.devices) InputSystem.DisableDevice(device);
            var keyboard=InputSystem.AddDevice<Keyboard>();
            var mouse=InputSystem.AddDevice<Mouse>();
            InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
            keyboard.MakeCurrent();mouse.MakeCurrent();
            // Batch mode does not draw between sample ticks. A compute field
            // needs every input edge and every timestep, including the trigger.
            bool temporal=false;
            foreach(var item in Wire.Unpack(frames)) {
                var manifest=JsonUtility.FromJson<Manifest>(item.json);
                if(manifest.views!=null && Array.Exists(manifest.views,v=>v.phases>1 || v.bounces>0 ||
                    (v.size!=null && Array.Exists(v.size,n=>n>1)))) temporal=true;
            }
            await Activate("set-v2",frames);
            open=false;
            Time.timeScale=1;
            StartCoroutine(Study(camera,target,keyboard,mouse,temporal,BitConverter.ToInt32(request,0),BitConverter.ToInt32(request,4)));
        }

        IEnumerator Study(Camera camera,RenderTexture target,Keyboard keyboard,Mouse mouse,bool temporal,int action,int delay) {
            var pixels=new Texture2D(Width,Height,TextureFormat.RGB24,false);
            bool canvasSeen=false;
            GameMod.ActionObserved=false;
            using(var output=new FileStream(Path.Combine(OfflineCursor.Scratch,"frames.rgb"),FileMode.Open,FileAccess.Write,FileShare.ReadWrite)) {
#if MODLAB_SAMPLING_CHECK
                // Dedicated DirectChecks preview only. Three consecutive frames after warm-up.
                for(int tick=0;tick<=delay+2;tick++) {
                    if(tick==12 || tick==15 || tick==16 || tick==19 || tick==20 || tick==23) {
                        bool down=tick%4==0;
                        int command=(action >> (8*((tick-12)/4)))&255;
                        if(command>=65 && command<=90) {
                            Key key=(Key)((int)Key.A+command-65);
#else
                for(int tick=0;tick<=delay+34;tick++) {
                    // Multi-key playtests use up to four packed ASCII controls. No commands or OS input.
                    bool sequence=action>255;
                    int index=sequence?(tick-12)/24:0;
                    int edge=sequence?(tick-12)%24:tick-12;
                    if(tick>=12 && index<4 && (edge==0 || edge==(sequence?18:3))) {
                        bool down=edge==0;
                        int command=(action>>(8*index))&255;
                        if(command>=65 && command<=90) {
                            Key key=(Key)((int)Key.A+command-65);
#endif
                            InputSystem.QueueStateEvent(keyboard,down?new KeyboardState(key):new KeyboardState());
                        } else if(command==1) InputSystem.QueueStateEvent(mouse,new MouseState().WithButton(MouseButton.Left,down));
                    }
                    yield return null;
                    if(GameMod.Active!=null && !GameMod.Active.HandlesPlayer) player.Tick(null);
                    session.Tick();
                    if(callbackFault || camera.targetTexture!=target || !camera.isActiveAndEnabled) {
                        Application.Quit(3);yield break;
                    }
                    // Advance gameplay between shots, including synthetic input and physics.
                    // Warm up the render graph before each sample without drawing every simulation tick.
                    if(!temporal && (tick<9 || (tick>11 && tick<delay+10) || (tick>delay+12 && tick<delay+32))) continue;
                    if(tick>=delay+32 && action==0) camera.transform.localRotation=Quaternion.Euler(-19,25,0);
                    // Only the isolated preview has a private render target. Overlay canvases
                    // normally bypass it. Include them in the same three sampled frames.
                    if(tick==11 || tick==delay+12 || tick==delay+34) {
                        foreach(var canvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None)) {
                            if(!canvas.isRootCanvas || !canvas.isActiveAndEnabled)continue;
                            if(canvas.renderMode==RenderMode.ScreenSpaceOverlay) {
                                canvas.renderMode=RenderMode.ScreenSpaceCamera;
                                canvas.worldCamera=camera;
                                canvas.planeDistance=camera.nearClipPlane+.01f;
                            }
                            if(canvas.worldCamera==camera)canvasSeen=true;
                        }
                        Canvas.ForceUpdateCanvases();
                    }
                    // Batch players can skip automatic camera rendering entirely.
                    // Submit the same URP camera stack for temporal and depth-aware effects.
                    UnityEngine.Rendering.RenderPipeline.SubmitRenderRequest(camera,
                        new UnityEngine.Rendering.RenderPipeline.StandardRequest {destination=target});
#if MODLAB_SAMPLING_CHECK
                    if(tick<delay) continue;
#else
                    if(tick!=11 && tick!=delay+12 && tick!=delay+34) continue;
#endif
                    var old=RenderTexture.active;
                    try {
                        RenderTexture.active=target;
                        pixels.ReadPixels(new Rect(0,0,Width,Height),0,0,false);
                        var bytes=pixels.GetRawTextureData();
                        output.Write(bytes,0,bytes.Length);
                    } finally { RenderTexture.active=old; }
                }
                // Report only bounded feature bits from the trusted view, never player logs.
                int flags=ViewPass.reconstructionEvidence;
                if(SystemInfo.graphicsDeviceType==UnityEngine.Rendering.GraphicsDeviceType.Direct3D12)flags|=8;
                if(canvasSeen)flags|=32;
                if(GameMod.ActionObserved)flags|=64;
                if(flags!=0)output.WriteByte((byte)flags);
                output.Flush();
            }
            Application.Quit(0);
        }
    }
}
#endif

// Batch-only variant of LiveSession. The guard installs this assembly only in
// its private copy of the player, never in the manager or gameplay installation.
using System;
using System.Collections;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace ModLab {
    public sealed partial class LiveSession {
        const int Width=768, Height=432;
        async Task Preview() {
            Time.timeScale=0;
            AudioListener.pause=true;
            Application.runInBackground=true;
            Time.captureDeltaTime=1f/30f;
            await Prepare();
            var camera=player.View.GetComponent<Camera>();
            var target=new RenderTexture(Width,Height,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
            if(!target.Create())throw new InvalidOperationException("No camera target.");
            camera.targetTexture=target;
            var request=File.ReadAllBytes(Path.Combine(Application.dataPath,"..","preview.bin"));
            int mode=BitConverter.ToInt32(request,0),count=BitConverter.ToInt32(request,4);
            if(count<1 || count>8 || (mode!=1 && mode!=2) || mode==2 && count!=2)
                throw new InvalidDataException("Invalid playtest");
            var steps=new ulong[count];
            for(int i=0;i<count;i++)steps[i]=BitConverter.ToUInt64(request,8+i*8);
            int offset=8+count*8;
            var batch=new byte[request.Length-offset];
            Buffer.BlockCopy(request,offset,batch,0,batch.Length);
            foreach(var device in InputSystem.devices)InputSystem.DisableDevice(device);
            var keyboard=InputSystem.AddDevice<Keyboard>();
            var mouse=InputSystem.AddDevice<Mouse>();
            InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
            keyboard.MakeCurrent();mouse.MakeCurrent();
            await Activate("set-v2",batch);
            open=false;
            Time.timeScale=1;
            StartCoroutine(Study(camera,target,keyboard,mouse,steps,mode==2));
        }

        // A-Z, Digit0-9, three mouse buttons, then these keys. No OS input.
        static readonly Key[] Specials={Key.Space,Key.LeftShift,Key.LeftCtrl,Key.Tab,Key.Enter,Key.UpArrow,Key.DownArrow,Key.LeftArrow,Key.RightArrow};
        static void InputStep(Keyboard keyboard,Mouse mouse,ulong mask) {
            var keys=new KeyboardState();
            for(int i=0;i<48;i++) {
                if((mask&(1UL<<i))==0 || i>=36 && i<=38)continue;
                var key=i<26?(Key)((int)Key.A+i):i<36?
                    (i==26?Key.Digit0:(Key)((int)Key.Digit1+i-27)):Specials[i-39];
                keys.Set(key,true);
            }
            var buttons=new MouseState();
            for(int i=0;i<3;i++)buttons=buttons.WithButton((MouseButton)i,(mask&(1UL<<(36+i)))!=0);
            InputSystem.QueueStateEvent(keyboard,keys);
            InputSystem.QueueStateEvent(mouse,buttons);
        }

        IEnumerator Study(Camera camera,RenderTexture target,Keyboard keyboard,Mouse mouse,ulong[] steps,bool clip) {
            var pixels=new Texture2D(Width,Height,TextureFormat.RGB24,false);
            bool canvasSeen=false;
            GameMod.ActionObserved=false;
            ulong previous=ulong.MaxValue;
            using(var output=new FileStream(Path.Combine(OfflineCursor.Scratch,"frames.rgb"),FileMode.Open,FileAccess.Write,FileShare.ReadWrite)) {
                for(int tick=0;tick<(clip?42:12+24*steps.Length);tick++) {
                    int step=(tick-12)/24,edge=(tick-12)%24;
                    ulong mask=tick<12?0:steps[step];
                    if(edge>=20)mask&=step+1<steps.Length?steps[step+1]:0;
                    if(previous!=mask){InputStep(keyboard,mouse,mask);previous=mask;}
                    yield return null;
                    if(GameMod.Active!=null && !GameMod.Active.HandlesPlayer)player.Tick(null);
                    session.Tick();
                    if(callbackFault || camera.targetTexture!=target || !camera.isActiveAndEnabled) {
                        Application.Quit(3);yield break;
                    }
                    bool sample=clip?tick>=12:tick==11 || tick>=12 && edge==18;
                    if(sample) {
                        foreach(var canvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None)) {
                            if(!canvas.isRootCanvas || !canvas.isActiveAndEnabled)continue;
                            if(canvas.renderMode==RenderMode.ScreenSpaceOverlay){
                                canvas.renderMode=RenderMode.ScreenSpaceCamera;
                                canvas.worldCamera=camera;
                                canvas.planeDistance=camera.nearClipPlane+.01f;
                            }
                            if(canvas.worldCamera==camera)canvasSeen=true;
                        }
                        Canvas.ForceUpdateCanvases();
                    }
                    UnityEngine.Rendering.RenderPipeline.SubmitRenderRequest(camera,
                        new UnityEngine.Rendering.RenderPipeline.StandardRequest {destination=target});
                    if(!sample)continue;
                    var old=RenderTexture.active;
                    try {
                        RenderTexture.active=target;
                        pixels.ReadPixels(new Rect(0,0,Width,Height),0,0,false);
                        var bytes=pixels.GetRawTextureData();
                        output.Write(bytes,0,bytes.Length);
                    } finally {RenderTexture.active=old;}
                }
                int flags=ViewPass.reconstructionEvidence;
                if(SystemInfo.graphicsDeviceType==UnityEngine.Rendering.GraphicsDeviceType.Direct3D12)flags|=8;
                if(canvasSeen)flags|=32;
                if(GameMod.ActionObserved)flags|=64;
                output.WriteByte((byte)flags);
            }
            Application.Quit(0);
        }
    }
}

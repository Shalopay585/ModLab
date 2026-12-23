#if MODLAB_LIVE || UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ModLab
{
    public sealed partial class LiveSession : MonoBehaviour
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern void DisableProcessWindowsGhosting();

        readonly OfflineCursor capture=new OfflineCursor();
        FileStream commands, replies;
        int sequence;
        bool open=true, busy;
#if !UNITY_EDITOR
        bool windowControl, priorVisible;
        CursorLockMode priorLock;
#endif
        LabPlayer player;
        LevelSession session;
        System.Collections.Generic.List<Rigidbody> props;
        Gameplay.PropMotion[] motions;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Begin()
        {
            var scene=SceneManager.GetActiveScene();
            if (scene.name!="Bootstrap" && scene.name!="SampleScene") return;
            var obj=new GameObject("ModLab session");
            DontDestroyOnLoad(obj);
            obj.AddComponent<LiveSession>();
        }

        GameplayHud hud;
        void LateUpdate() {
            if(hud==null) return;
            hud.Begin();
            if(!open && !busy) session?.DrawHud(hud);
            hud.End();
        }
#if MODLAB_DIRECT && !UNITY_EDITOR
        bool callbackFault;
        void Observe(string message,string trace,LogType type) {
            if(type==LogType.Exception && GameMod.Active!=null) callbackFault=true;
        }
#endif

        async void Start()
        {
            try {
#if UNITY_EDITOR
                open=false;
                Cursor.lockState=CursorLockMode.Locked;
                Cursor.visible=false;
                await Prepare();
#else
#if MODLAB_DIRECT
                Application.logMessageReceived+=Observe;
                if(Application.isBatchMode) {
                    busy=true;
                    await Preview();
                    return;
                }
#endif
                DisableProcessWindowsGhosting();
                Application.runInBackground=true;
                Time.timeScale=0;
                Cursor.visible=true;
                capture.Open();
                commands=new FileStream(Path.Combine(Application.dataPath,"..","session.in"),
                    FileMode.Open,FileAccess.Read,FileShare.ReadWrite,1);
                replies=new FileStream(Path.Combine(OfflineCursor.Scratch,"session.out"),
                    FileMode.Open,FileAccess.Write,FileShare.ReadWrite,1);
                await Prepare();
                Reply(Result.Ready);
#endif
            } catch(Exception e) { Debug.LogException(e); Application.Quit(1); }
        }

        async Task Prepare()
        {
            var level=SceneManager.GetActiveScene();
            if (level.name=="Bootstrap") {
                await SceneManager.LoadSceneAsync("SampleScene",LoadSceneMode.Additive);
                if (!this) return;
                level=SceneManager.GetSceneByName("SampleScene");
                SceneManager.SetActiveScene(level);
            }
            foreach (var obj in level.GetRootGameObjects())
                if (obj.GetComponent<Camera>()) obj.SetActive(false);
            Router.Stop();
            player=new LabPlayer(transform);
            hud=new GameplayHud(transform);
            session=new LevelSession(level,player);
            RefreshProps();
            Debug.Log("Live supervised playground ready.");
        }

        void RefreshProps()
        {
            props=session.Props;
            motions=new Gameplay.PropMotion[props.Count];
            for(int i=0;i<motions.Length;i++) motions[i]=new Gameplay.PropMotion();
        }

        void Reply(Result result)
        {
            var data=Wire.Reply(sequence,result);
            replies.Position=0;
            replies.Write(data,0,data.Length);
            replies.Flush();
        }

        async Task Activate(string json,byte[] bytes)
        {
            if(!open || json!="set-v2") throw new InvalidOperationException();
            var batch=Wire.Unpack(bytes);
            var verified=new List<(Manifest data,ModSet code)>();
            var version=Resources.Load<TextAsset>("BuildVersion").text.Trim();
            foreach(var item in batch) {
                var data=JsonUtility.FromJson<Manifest>(item.json);
                if(!data.CompatibleWith(version) || verified.Any(p=>p.data.Conflict(data)!=null)) throw new InvalidDataException("Incompatible revision.");
                data.ValidateCode();
                var path=Path.Combine(OfflineCursor.Scratch,data.Identity()+".txt");
                File.WriteAllBytes(path,item.program);
                var code=await data.LoadCode(path);
                verified.Add((data,code));
            }
            await session.Replace(verified);
            RefreshProps();
        }

        async void Command(Operation op,string json,byte[] bytes)
        {
            busy=true;
            sequence++;
            try {
                switch(op) {
                    case Operation.Pause:
                        open=true;
                        Time.timeScale=0;
                        capture.Signal(false);
                        Cursor.visible=true;
                        break;
                    case Operation.Resume:
#if MODLAB_DIRECT && !UNITY_EDITOR
                        var tuning=bytes.Length==0?new Tuning():JsonUtility.FromJson<Tuning>(System.Text.Encoding.UTF8.GetString(bytes));
                        GameMod.Active?.Configure(tuning.changes??Array.Empty<Adjustment>());
#endif
                        open=false;
                        Time.timeScale=1;
                        Cursor.visible=false;
                        break;
                    case Operation.Activate: await Activate(json,bytes); break;
                    case Operation.Disable:
                        if(!open) throw new InvalidOperationException();
                        await session.Replace(new List<(Manifest,ModSet)>());
                        RefreshProps();
                        break;
                }
                if(this) Reply(Result.Done);
            } catch(Exception e) {
                Debug.LogException(e);
                if(this) Reply(Result.Rejected);
            } finally { busy=false; }
        }

        void FixedUpdate()
        {
            if(open || player==null || (!Application.isFocused && !Application.isBatchMode)) return;
            for(int i=0;i<props.Count;i++) {
                var rb=props[i];
                if(!rb) continue;
                var force=motions[i].Acceleration(rb.position,rb.linearVelocity,player.View.parent.position,
                    player.View.forward,rb.gameObject.name=="Movable crate",Time.fixedDeltaTime);
                if(force.sqrMagnitude>0.000001f) rb.AddForce(Vector3.ClampMagnitude(force,100),ForceMode.Acceleration);
            }
        }

        void Update()
        {
            if(player==null || busy) return;
            try {
#if UNITY_EDITOR
                if(UnityEngine.InputSystem.Keyboard.current?.escapeKey.wasPressedThisFrame==true) {
                    open=!open;
                    Time.timeScale=open?0:1;
                    Cursor.visible=open;
                    Cursor.lockState=open?CursorLockMode.None:CursorLockMode.Locked;
                }
#else
                var op=Wire.Read(commands,sequence,out var json,out var bytes);
                if(op!=0) { Command(op,json,bytes); return; }
                // Make the native frame reachable without opening the suspended menu.
                bool adjust=!open && Application.isFocused &&
                    UnityEngine.InputSystem.Keyboard.current?.leftAltKey.isPressed==true;
                if(adjust && !windowControl) {
                    priorVisible=Cursor.visible;
                    priorLock=Cursor.lockState;
                    Cursor.lockState=CursorLockMode.None;
                    Cursor.visible=true;
                } else if(!adjust && windowControl && !open) {
                    Cursor.lockState=priorLock;
                    Cursor.visible=priorVisible;
                }
                windowControl=adjust;
                capture.Signal(!open && !adjust && Application.isFocused);
                if(adjust) return;
#endif
                if(open || !Application.isFocused) return;
                try {
#if MODLAB_DIRECT && !UNITY_EDITOR
                    if(callbackFault) {
                        callbackFault=false;
                        if(GameMod.Active!=null) throw new InvalidOperationException("A mod callback failed.");
                    }
                    if(GameMod.Active==null || !GameMod.Active.HandlesPlayer)
#endif
                        player.Tick(null);
                    if(Router.Fault==null) session.Tick();
                    if(Router.Fault!=null) throw new InvalidOperationException(Router.Fault);
                } catch(Exception e) {
                    Debug.LogException(e);
#if MODLAB_DIRECT && !UNITY_EDITOR
                    callbackFault=false;
#endif
                    open=true; Time.timeScale=0;
                    capture.Signal(false);
                    if(replies!=null) Reply(Result.Fault);
                }
            } catch(Exception e) { Debug.LogException(e); Application.Quit(1); }
        }

        void OnDestroy()
        {
#if MODLAB_DIRECT && !UNITY_EDITOR
            Application.logMessageReceived-=Observe;
#endif
            session?.Dispose();
            commands?.Dispose();
            replies?.Dispose();
            capture.Dispose();
        }
    }
}
#endif

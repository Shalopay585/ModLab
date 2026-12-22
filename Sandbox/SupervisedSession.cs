using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ModLab
{
    public sealed class LabSession : MonoBehaviour
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern void DisableProcessWindowsGhosting();

        readonly OfflineCursor capture=new OfflineCursor();
        FileStream commands, replies;
        int sequence;
        bool open=true, busy;
        LabPlayer player;
        WorldRuntime world;
        System.Collections.Generic.List<Rigidbody> props;
        Gameplay.PropMotion[] motions;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Begin()
        {
            var scene=SceneManager.GetActiveScene();
            if (scene.name!="Bootstrap" && scene.name!="SampleScene") return;
            var obj=new GameObject("ModLab session");
            DontDestroyOnLoad(obj);
            obj.AddComponent<LabSession>();
        }

        async void Start()
        {
            try {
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
            props=Playground.Create(level);
            motions=new Gameplay.PropMotion[props.Count];
            for(int i=0;i<motions.Length;i++) motions[i]=new Gameplay.PropMotion();
            player=new LabPlayer(transform);
            Debug.Log("S2 supervised playground ready.");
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
            if(!open || Router.Active || world!=null) throw new InvalidOperationException();
            var data=JsonUtility.FromJson<Manifest>(json);
            var path=Path.Combine(OfflineCursor.Scratch,"program.txt");
            File.WriteAllBytes(path,bytes);
            var code=await data.LoadCode(path);
            if(!this) return;
            world=code.World!=null ? new WorldRuntime(code,props) : null;
            Router.Activate(code);
        }

        void Disable()
        {
            Router.Stop();
            player?.ResetView();
            world?.Dispose();
            world=null;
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
                        open=false;
                        Time.timeScale=1;
                        Cursor.visible=false;
                        break;
                    case Operation.Activate: await Activate(json,bytes); break;
                    case Operation.Disable:
                        if(!open) throw new InvalidOperationException();
                        Disable();
                        break;
                }
                if(this) Reply(Result.Done);
            } catch(Exception e) {
                Debug.LogException(e);
                Disable();
                if(this) Reply(Result.Rejected);
            } finally { busy=false; }
        }

        void FixedUpdate()
        {
            if(open || player==null || !Application.isFocused) return;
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
                var op=Wire.Read(commands,sequence,out var json,out var bytes);
                if(op!=0) { Command(op,json,bytes); return; }
                capture.Signal(!open && Application.isFocused);
                if(open || !Application.isFocused) return;
                try {
                    player.Tick(null);
                    if(Router.Fault==null) world?.Tick(player);
                    if(Router.Fault!=null) throw new InvalidOperationException(Router.Fault);
                } catch(Exception e) {
                    Debug.LogException(e);
                    Disable();
                    Reply(Result.Fault);
                }
            } catch(Exception e) { Debug.LogException(e); Application.Quit(1); }
        }

        void OnDestroy()
        {
            Disable();
            commands?.Dispose();
            replies?.Dispose();
            capture.Dispose();
        }
    }
}

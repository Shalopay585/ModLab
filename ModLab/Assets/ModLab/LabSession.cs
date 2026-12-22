using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace ModLab
{
    [Serializable] internal class Job {
        public string id, prompt, stage, started, kind;
        public bool complete;
        public string[] activity;
    }

#if !MODLAB_LIVE && !UNITY_EDITOR
    public sealed class LabSession : MonoBehaviour
    {
        HttpClient http;
        string device="local";
#if MODLAB_S1
        readonly OfflineCursor capture = new OfflineCursor();
        static string ProfilePath => OfflineCursor.Scratch;
#else
        static string ProfilePath => Application.persistentDataPath;
#endif
        string LinkPath => Path.Combine(ProfilePath,"ModLab-M4.device");
        bool Remote=>device!="local";
        bool Saved=>File.Exists(LinkPath);
        void Connect()
        {
            if(Saved && !File.Exists(LinkPath+".local")) {
                try {
                    var link=PeerLink.Load(LinkPath);
                    http=link.Connect();
                    device=link.Device;
                    return;
                } catch(Exception) { pairingMessage="Could not read the pairing. Using localhost."; }
            }
            device="local";
            http=new HttpClient(new HttpClientHandler {UseProxy=false,AllowAutoRedirect=false}) {
                BaseAddress=new Uri("http://127.0.0.1:48739/"),Timeout=TimeSpan.FromSeconds(5),MaxResponseContentBufferSize=1048576
            };
            http.DefaultRequestHeaders.Add("X-ModLab",PeerLink.Protocol);
        }
        LabPlayer player;
        LabMenu menu;
        WorldRuntime world;
        LogicPort port;
        Job job;
        Manifest candidate;
        System.Collections.Generic.List<Rigidbody> props;
        Gameplay.PropMotion[] motions;
        Manifest installedInfo;
        bool author=true;
        string Slot(bool gameplay) => Path.Combine(ProfilePath,"ModLab-M4",device,gameplay?"gameplay":"strafe");
        string root => Slot(author);
        bool open, online, working, exiting, checking;
        string pairingMessage;
        float nextPoll;
        string feedback="Request a gameplay mod with Codex.";
        string title="Gameplay mod";
        string Install => Path.Combine(root,"installed");
        string Trash => Path.Combine(root,"trash");
        string Latest => Path.Combine(root,"latest.json");
        bool Installed => Directory.Exists(Install);
        bool Enabled => author ? (Router.Active || world!=null) : port!=null;
        bool Running => job!=null && !job.complete;
        bool CanLaunch {
            get {
#if MODLAB_LOCAL && !UNITY_EDITOR
                return !Remote && File.Exists(Path.Combine(Application.streamingAssetsPath,"local-host.txt"));
#else
                return false;
#endif
            }
        }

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
#if MODLAB_S1
            capture.Open();
            menu=new LabMenu(transform, action => { if (action=="Close") SetOpen(false); });
#else
            Connect();
            menu=new LabMenu(transform,Act);
#endif
            SetOpen(false);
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
            await LoadSlots();
#if MODLAB_S1
            feedback="S1.2 offline sandbox test. Press Esc to resume.";
            Debug.Log("S1.2 playground and temporary profiles ready.");
#endif
        }

        async Task LoadSlots()
        {
            working=true;
            foreach (bool profile in new[]{false,true}) {
                LoadProfile(profile);
                if (Installed && File.Exists(Path.Combine(Install,"enabled"))) {
                    try { await Enable(Install); }
                    catch (Exception e) { feedback=e.Message; Debug.LogWarning(e); }
                }
                if (exiting) return;
            }

            working=false;
            nextPoll=0;
        }

        void LoadProfile(bool isGameplay)
        {
            author=isGameplay;
            Directory.CreateDirectory(root);
            menu.SetProfile(author);
            title=author?"Gameplay mod":"Side step";
            candidate=null;
            installedInfo=null;
            job=null;
            feedback=author?"Request a gameplay change.":"Fixed Side step fixture.";
            try {
                if (Installed && author)
                    title=(installedInfo=JsonUtility.FromJson<Manifest>(File.ReadAllText(Path.Combine(Install,"manifest.json")))).title;
                if (File.Exists(Latest)) job=JsonUtility.FromJson<Job>(File.ReadAllText(Latest));
                if (job!=null && !Guid.TryParse(job.id,out _)) job=null;
            } catch (Exception) { feedback="History unavailable."; }
            if (job!=null && job.complete && !Installed) feedback=job.stage;
            nextPoll=0;
        }

        void SetOpen(bool value)
        {
            open=value;
            port?.Pause();
            menu.Show(value);
            Time.timeScale=open?0:1;
#if MODLAB_S1
            capture.Signal(!open && player!=null && Application.isFocused);
#else
            Cursor.lockState=open?CursorLockMode.None:CursorLockMode.Locked;
#endif
            Cursor.visible=open;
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
            if (menu==null) return;
            if (Keyboard.current?.escapeKey.wasPressedThisFrame==true) SetOpen(!open);
            else if (!open && player!=null && Application.isFocused) {
                try { player.Tick(port); }
                catch (Exception e) { StopStrafe(); feedback=e.Message; }
                try {if(Router.Fault==null) world?.Tick(player);}
                catch (Exception e) {
                    Debug.LogException(e);
                    FailGameplay("Mod disabled. "+e.Message);
                }
            }
            if (Router.Fault!=null) FailGameplay(Router.Fault);
#if MODLAB_S1
            capture.Signal(!open && player!=null && Application.isFocused);
#endif
            if (http!=null && player!=null && !checking && !working && Time.unscaledTime>=nextPoll) Refresh();
            string status=Running ? (online?job.stage:"Host offline. Reconnect to check the job.") : feedback;
            if(pairingMessage!=null) status=pairingMessage;
            if (Running && DateTimeOffset.TryParse(job.started,out var start))
                status+="   /   "+Math.Max(0,(int)(DateTimeOffset.UtcNow-start).TotalSeconds)+"s";
            menu.Draw(online,Remote,Saved,CanLaunch,Installed,Enabled,Directory.Exists(Trash),job,
                working,status,title,author,port!=null,candidate,installedInfo,world?.Count??-1,world?.Notice);
        }

        void Store(Job result)
        {
            if (result==null || !Guid.TryParse(result.id,out _)) throw new InvalidDataException("Invalid job.");
            job=result;
            File.WriteAllText(Latest,JsonUtility.ToJson(job));
            if (job.complete) feedback=job.stage=="Ready"?"Ready for review. Press Esc.":job.stage;
        }

        async void Refresh()
        {
            checking=true;
            var client=http;
            var previous=job;
            try {
                using var health=await client.GetAsync("health");
                if(client!=http || exiting || working) return;
                online=health.IsSuccessStatusCode && await health.Content.ReadAsStringAsync()==PeerLink.Healthy;
                if(online) {
                    if(feedback=="Paired. Checking host…" || feedback=="Checking connection…") feedback="Host online.";
                }
                if(health.StatusCode==System.Net.HttpStatusCode.Unauthorized) pairingMessage="Device access revoked. Ask the host for a fresh invitation.";
                if (online && previous!=null && !working && previous==job) {
                    if (Running) {
                        using var reply=await http.GetAsync("jobs/"+previous.id);
                        if (!working && previous==job) {
                            if (reply.StatusCode==System.Net.HttpStatusCode.NotFound) {
                                previous.complete=true;
                                previous.stage="Interrupted";
                                Store(previous);
                            } else {
                                reply.EnsureSuccessStatusCode();
                                Store(JsonUtility.FromJson<Job>(await reply.Content.ReadAsStringAsync()));
                            }
                        }
                    }
                    if (job?.stage=="Ready" && candidate==null && !working && !Installed) {
                        string id=job.id;
                        var data=JsonUtility.FromJson<Manifest>(await http.GetStringAsync("jobs/"+id+"/manifest"));
                        if (author) data.ValidateCode(id); else data.Validate();
                        if (id==job?.id && !working && job.stage=="Ready" && !Installed) candidate=data;
                    }
                }
            } catch (InvalidDataException e) { feedback=e.Message; }
              catch (Exception) { if(client==http) online=false; }
            finally { checking=false; nextPoll=client!=http?0:Time.unscaledTime+(Running?.4f:3f); }
        }

        async void Act(string action)
        {
            if (action=="Close") { SetOpen(false); return; }
            if (working || player==null) return;
            pairingMessage=null;
            working=true;
            try {
                switch(action) {
                    case "Gameplay AI":
                    case "Side step":
                        if (!Running) {LoadProfile(action=="Gameplay AI"); menu.Select(0);}
                        break;
                    case "Reopen review":
                        if (job?.stage=="Dismissed" && !Installed) {
                            job.stage="Ready";
                            Store(job);
                            menu.Select(0);
                        }
                        break;
                    case "Dismiss":
                        candidate=null;
                        job.stage="Dismissed";
                        Store(job);
                        break;
                    case "Start local server":
#if MODLAB_LOCAL && !UNITY_EDITOR
                        if (await Available()) break;
                        string exe=File.ReadAllText(Path.Combine(Application.streamingAssetsPath,"local-host.txt"));
                        if (!File.Exists(exe) || Path.GetFileName(exe)!="ModHost.exe") throw new IOException("Host not found.");
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe,
                            "--parent "+System.Diagnostics.Process.GetCurrentProcess().Id) {
                            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(exe)
                        })?.Dispose();
                        feedback="Starting local service…";
#endif
                        break;
                    case "Use local":
                    case "Use saved":
                    case "Paste invite":
                        if(action=="Paste invite") {
                            pairingMessage="Connecting to the private host…";
                            var peer=await PeerLink.Pair(GUIUtility.systemCopyBuffer);
                            if(exiting) return;
                            peer.Save(LinkPath);
                        }
                        if(action=="Use local") File.WriteAllText(LinkPath+".local","1");
                        else File.Delete(LinkPath+".local");
                        StopGameplay();
                        port?.Dispose();
                        port=null;
                        player.StopMod();
                        http?.Dispose();
                        online=false;
                        pairingMessage=null;
                        Connect();
                        menu.Select(0);
                        await LoadSlots();
                        break;
                    case "Retry": pairingMessage=null; feedback="Checking connection…"; break;
                    case "Submit":
                    case "Cancel":
                        bool cancel=action=="Cancel";
                        var request=cancel?job:new Job { id=Guid.NewGuid().ToString(),prompt=menu.Prompt, kind=author?"gameplay":"fixture" };
                        if (request==null || string.IsNullOrWhiteSpace(request.prompt)) throw new IOException("Enter a prompt first.");
                        if(request.prompt.IndexOf("ML4|",StringComparison.OrdinalIgnoreCase)>=0 ||
                            request.prompt.IndexOf("ML3|",StringComparison.OrdinalIgnoreCase)>=0 ||
                            request.prompt.IndexOf("DEVICE|",StringComparison.OrdinalIgnoreCase)>=0) throw new IOException("Keep invitations out of prompts.");
                        if(!cancel) {
                            request.stage="Submitting";
                            request.started=DateTimeOffset.UtcNow.ToString("o");
                            Store(request);
                        }
                        string uri=cancel?"jobs/"+request.id+"/cancel":"jobs";
                        using (var body=new StringContent(JsonUtility.ToJson(request),Encoding.UTF8,"application/json"))
                        using (var response=await http.PostAsync(uri,body)) {
                            if (!response.IsSuccessStatusCode && !cancel && (int)response.StatusCode<500) {
                                request.stage=response.StatusCode==System.Net.HttpStatusCode.Conflict?"Host busy. Try again later.":"Request rejected. Check connection and prompt.";
                                request.complete=true;
                                Store(request);
                                break;
                            }
                            response.EnsureSuccessStatusCode();
                            var result=JsonUtility.FromJson<Job>(await response.Content.ReadAsStringAsync());
                            if (result.id!=request.id) throw new IOException("Mismatched job.");
                            candidate=null;
                            Store(result);
                            menu.Select(0);
                        }
                        break;
                    case "Apply":
                        if (candidate==null || Installed || job?.stage!="Ready") break;
                        feedback="Checking downloaded files…";
                        var prefix="jobs/"+job.id+"/";
                        var bytes=author?null:await http.GetByteArrayAsync(prefix+"bundle");
                        var program=await http.GetByteArrayAsync(prefix+"logic");
                        if (author) candidate.VerifyCode(program); else candidate.Verify(bytes,program);
                        var stage=Path.Combine(root,"stage-"+Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(stage);
                        if (!author) File.WriteAllBytes(Path.Combine(stage,"strafe.bundle"),bytes);
                        File.WriteAllBytes(Path.Combine(stage,author?"gameplay.logic":"strafe.logic"),program);
                        File.WriteAllText(Path.Combine(stage,"manifest.json"),JsonUtility.ToJson(candidate));
                        try { await Enable(stage); }
                        catch { if(Directory.Exists(stage)) Directory.Delete(stage,true); throw; }
                        candidate=null;
                        job.stage="Installed";
                        Store(job);
                        menu.Select(1);
                        break;
                    case "Enable": await Enable(Install); break;
                    case "Disable": Disable(); feedback=title+" disabled."; break;
                    case "Move to trash":
                        Disable();
                        if (Directory.Exists(Trash)) Directory.Move(Trash,Trash+"-"+Guid.NewGuid().ToString("N"));
                        Directory.Move(Install,Trash);
                        feedback="Moved to local trash.";
                        break;
                    case "Restore":
                        if (Installed || Running || candidate!=null) break;
                        Directory.Move(Trash,Install);
                        if (author) title=(installedInfo=JsonUtility.FromJson<Manifest>(File.ReadAllText(Path.Combine(Install,"manifest.json")))).title;
                        feedback="Restored. Enable when ready.";
                        menu.Select(1);
                        break;
                }
            } catch (Exception e) {
                feedback=action=="Paste invite" && !(e is InvalidDataException) ? "Pairing failed. Check the VPN, host, invitation and system clock." :
                    e is HttpRequestException ? "Connection failed. Retry when the host is available." : e.Message;
                if(action=="Paste invite") pairingMessage=feedback;
                Debug.LogWarning("[ModLab] "+e);
            } finally { working=false; nextPoll=0; }
        }

        async Task<bool> Available()
        {
            try { return await http.GetStringAsync("health")==PeerLink.Healthy; }
            catch (HttpRequestException) { return false; }
        }

        async Task Enable(string dir)
        {
            var data=JsonUtility.FromJson<Manifest>(File.ReadAllText(Path.Combine(dir,"manifest.json")));
            if (author) {
                var code=await data.LoadCode(Path.Combine(dir,"gameplay.logic"));
                if (exiting) return;
                var layer=code.World!=null?new WorldRuntime(code,props):null;
                try {
                    File.WriteAllText(Path.Combine(dir,"enabled"),"1");
                    if (dir!=Install) Directory.Move(dir,Install);
                    Router.Activate(code);
                    world=layer;
                } catch {layer?.Dispose();throw;}
                installedInfo=data;
                title=data.title;
                feedback=title+" enabled.";
                return;
            }
            var path=Path.Combine(dir,"strafe.bundle");
            var logic=File.ReadAllBytes(Path.Combine(dir,"strafe.logic"));
            data.Verify(File.ReadAllBytes(path),logic);
            var description=await data.ReadDescriptor(path);
            if (exiting) return;
            var child=new LogicPort(Encoding.UTF8.GetString(logic));
            try {
                await child.Connect();
                if (exiting) {child.Dispose();return;}
                File.WriteAllText(Path.Combine(dir,"enabled"),"1");
                if (dir!=Install) Directory.Move(dir,Install);
                port=child;
                title=description.Split('\n')[0].Trim();
                feedback="Side step enabled. Tap Q.";
            } catch { child.Dispose(); throw; }
        }

        void StopGameplay()
        {
            Router.Stop();
            player?.ResetView();
            world?.Dispose();
            world=null;
        }

        void FailGameplay(string message)
        {
            feedback=message;
            StopGameplay();
            string flag=Path.Combine(Slot(true),"installed","enabled");
            if(File.Exists(flag)) File.Delete(flag);
        }

        void Disable()
        {
            if (author) {
                StopGameplay();
                if (Installed) File.Delete(Path.Combine(Install,"enabled"));
            } else StopStrafe();
        }

        void StopStrafe()
        {
            port?.Dispose();
            port=null;
            player.StopMod();
            File.Delete(Path.Combine(Slot(false),"installed","enabled"));
        }

        void OnDestroy()
        {
            exiting=true;
            StopGameplay();
            port?.Dispose();
            http?.Dispose();
            Time.timeScale=1;
#if MODLAB_S1
            capture.Dispose();
#else
            Cursor.lockState=CursorLockMode.None;
#endif
            Cursor.visible=true;
        }
    }
#endif
}

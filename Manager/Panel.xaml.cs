using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;

namespace ModLab;

internal partial class Panel : Window
{
    readonly DispatcherTimer timer=new() {Interval=TimeSpan.FromMilliseconds(25)};
    readonly string[] pages={"Create","Installed Mods","History","Trash","Connection","Scenes","Generations","Mod Settings"};
    readonly TextBlock composerLabel=new();
    readonly Button[] nav=new Button[8];
    Package reviewedCopy;
    Manifest reviewedMeta;
    readonly TextBox prompt=new() {
        MaxLength=Host.PromptLimit,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=146,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(11),
        Background=Brushes.Transparent,BorderThickness=new Thickness(0),
        Foreground=Brushes.White,CaretBrush=Brushes.White,FontSize=15
    };
    Player player;
    Desktop desktop;
    Host host;
    Library Lib=>host.Library;
    PromptEdit edit;
    int page;
    long nextPoll,lastBeat;
    int beat;
    bool busy,playing,closing,recover,confirm;
    string notice;
    static Brush ColorBrush(string color)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    Brush Mint=>(Brush)Resources["Mint"];
    Brush Sub=>(Brush)Resources["Sub"];
    internal void Preview(bool parallel=false,bool scenes=false,string screen="")
    {
        using var test=new Host(false,Path.Combine(AppContext.BaseDirectory,"preview"));
        host=test;
        if(scenes) { page=5; Width=1920;Height=1080;Studio.Height=842; }
        if(parallel || screen=="--preview-live") {
            page=6;
            var now=DateTimeOffset.UtcNow;
            Lib.History=new() {
                new Job(Guid.NewGuid(),"Build a magnetic rail between the rooftops",now.AddSeconds(-18),"Laying out rails and sparks",false,"gameplay"),
                new Job(Guid.NewGuid(),"Add a grappling hook with a spring cable",now.AddSeconds(-73),"Reviewing the grapple controller",false,"gameplay"),
                new Job(Guid.NewGuid(),"Give me a fireball spell",now.AddSeconds(-90),"Ready",true,"gameplay")
            };
            Lib.Pending=new(){Lib.History[2].Id};
            for(int i=0;i<2;i++) {
                var duration=i==0?18000:73000;
                Lib.History[i]=Lib.History[i] with {Timeline=[
                    new(1,"Screener","","Check request",0,1200,"done"),
                    new(2,"Art director","","Plan",1200,5300,"done"),
                    new(3,"Gameplay author","","Implement controls",5300,duration-2000,"done"),
                    new(4,"3D artist","Hook","Sculpt",5400),
                    new(5,"3D artist","Cable","Model",5500,duration-4100,"done"),
                    new(6,"UI author","","Design HUD",6200),
                    new(7,"Camera","","Playtest",duration-2000)
                ]};
            }
        }
        if(screen=="--preview-narrow"){Width=Studio.Width=720;Height=Studio.Height=460;}
        if(screen=="--preview-review") inspecting=Lib.Review;
        if(screen=="--preview-inspector") {page=previousPage=1;inspecting=Lib.Review;}
        if(screen=="--preview-live") {page=6;tracking=Lib.History.FirstOrDefault()?.Id;}
        if(screen=="--preview-library") page=1;
        if(screen=="--preview-settings") {page=7;previewOptions=true;}
        if(screen=="--preview-history") page=2;
        if(screen=="--preview-connection") page=4;
        if(screen=="--preview-queue") {page=6;generationTab=1;}
        if(screen=="--preview-loading") ShowLoading("Preparing the first frames…","Research Station");
        notice="Press Esc to play. Your game pauses whenever this window opens.";
        Draw();
        State.Text="GAME PAUSED";
        Resume.IsEnabled=true;
        var surface=(FrameworkElement)Content;
        surface.Measure(new Size(Width,Height));
        surface.Arrange(new Rect(0,0,Width,Height));
        surface.UpdateLayout();
        var bitmap=new RenderTargetBitmap((int)Width,(int)Height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var image=new PngBitmapEncoder();
        image.Frames.Add(BitmapFrame.Create(bitmap));
        using var output=File.Create(Path.Combine(AppContext.BaseDirectory,"preview.png"));
        image.Save(output);
    }
    public Panel()
    {
        InitializeComponent();
        Loading.Stop.Click+=(_,_)=>StopLoading();
#if MODLAB_VERSIONED
        WireServer();
        ReleaseLabel.Text="v"+LocalProof.Release;
        Title+="   "+ReleaseLabel.Text;
#endif
        // Native WPF units at monitor DPI. Tall screens show more cards at the same font size.
        CanvasArea.SizeChanged+=(_,_)=>{
            bool compact=narrow;
            int priorColumns=Columns;
            Studio.Height=Math.Clamp(Math.Floor(CanvasArea.ActualHeight),420,1480);
            Studio.Width=Math.Clamp(Math.Floor(CanvasArea.ActualWidth),690,1850);
            Rail.Width=new GridLength(narrow?65:166);
            prompt.Height=Studio.Height<540?76:Math.Clamp(Math.Floor(Studio.Height*.28),105,355);
            if(host!=null && (compact!=narrow || Columns!=priorColumns)) Draw();
        };
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        foreach(string name in new[]{pages[0],pages[6],pages[1],pages[7],pages[5],pages[2],pages[3],pages[4]}) {
            var button=Button(name,()=>{page=Array.IndexOf(pages,name); tracking=inspecting=null;filter=null;trashChoice=null; Scroll.ScrollToTop(); confirm=false; notice=null; Draw();return Task.CompletedTask;});
            string[] icons={"\uE710","\uE8B7","\uE81C","\uE74D","\uE968","\uE909","\uE9D9","\uE713"};
            var row=new StackPanel {Orientation=Orientation.Horizontal};
            row.Children.Add(new TextBlock {FontFamily=new FontFamily("Segoe MDL2 Assets"),Text=icons[Array.IndexOf(pages,name)],FontSize=17,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,14,0)});
            row.Children.Add(name==pages[0]?composerLabel:new TextBlock {Text=name});
            button.Content=row;
            button.HorizontalContentAlignment=HorizontalAlignment.Left;
            button.Margin=new Thickness(0,0,8,6);
            button.Padding=new Thickness(11,10,0,10);
            nav[Array.IndexOf(pages,name)]=button;
            button.ToolTip=name;
            System.Windows.Automation.AutomationProperties.SetName(button,name);
            (name==pages[4]?BottomNav:Navigation).Children.Add(button);
        }
        timer.Tick+=Tick;
        Loaded+=async (_,_)=>{
            if(desktop!=null) return;
            desktop=new Desktop(this,()=>Toggle(null,null));
            try { host=Host.OpenSelected(); }
            catch { host=new Host(false); notice="Saved profile unavailable. Using local."; }
            timer.Start();
            await Act(Launch);
        };
        Closed+=(_,_)=>{
            closing=true;
#if MODLAB_VERSIONED
            privateServer.Dispose();
#endif
            timer.Stop();
            desktop?.Dispose();
            player?.Dispose();
            host?.Dispose();
        };
    }
    void ShowLoading(string phase,string title=null)
    {
        if(Loading.Visibility!=Visibility.Visible) {
            Loading.Scene.Text="ModLab";
            Loading.Visibility=Visibility.Visible;
        }
        if(title!=null) Loading.Scene.Text=title;
        Loading.Phase.Text=phase;
        Loading.Stop.IsEnabled=player!=null && !player.StopRequested;
    }
    void StopLoading()
    {
        if(player==null || !Loading.Stop.IsEnabled) return;
        player.StopRequested=true;
        Loading.Stop.IsEnabled=false;
        Loading.Phase.Text="Stopping the player…";
    }
    async Task Launch()
    {
        confirm=false;
        playing=false;
        var old=player;
        player=null;
        sceneName="Outdoor playground";
        ShowLoading("Starting the isolated player…");
        old?.Dispose();
        State.Text="STARTING";
        notice="Checking Windows isolation and preparing the playground…";
        Draw();
        var fresh=await Task.Run(()=>new Player());
        if(closing) { fresh.Dispose(); return; }
        player=fresh;
        ShowLoading("Opening the playground…");
        await player.Ready(recover?()=>desktop.ShowMenu(player.Pid):null);
        if(recover) {
            Lib.SafeMode(); recover=false;
            notice="Clean session. All mods are disabled.";
            return;
        }
        desktop.BehindLoadingScreen(player.Pid);
        notice=null;
        await RestoreProfile();
        if(!closing) await Play();
    }
    async Task RestoreProfile()
    {
        ShowLoading("Checking installed mods…");
        foreach(var entry in Lib.Installed.ToArray()) {
            if(!entry.Value.Enabled) continue;
            try { await Task.Run(()=>Lib.Details(entry.Value.Id)); }
            catch {Lib.Installed[entry.Key]=entry.Value with {Enabled=false};notice="Incompatible mod disabled. Open Installed Mods to update it.";Lib.Save();}
            if(closing) return;
            if(player.StopRequested) throw new OperationCanceledException();
        }
        var destination=Lib.ResolveScene(Lib.Installed);
        if(destination!=Lib.Scene) { Lib.Scene=destination;Lib.Save(); }
        if(Lib.Active()==0) return;
        try {
            if(!await LoadScene(destination)) throw new InvalidDataException("The saved set could not be restored.");
        } catch(OperationCanceledException) { throw; }
        catch { if(!closing) Lib.SafeMode(); throw; }
    }
    string sceneName="Outdoor playground";
    async Task<bool> LoadScene(Guid? destination)
    {
        ShowLoading("Checking scene files…");
        var lib=Lib;
        var slots=new Dictionary<Guid,Slot>(lib.Installed);
        var packages=await Task.Run(()=>lib.ActiveSet(slots,destination));
        return await ApplyScene(packages);
    }
    async Task<bool> ApplyScene(Package[] packages)
    {
        if(closing || player==null || player.StopRequested) throw new OperationCanceledException();
        string title=packages.Select(p=>p.Metadata()).FirstOrDefault(m=>m.AddsScene || m.ReplacesScene)?.title??"Outdoor playground";
        ShowLoading("Loading the scene…",title);
        if(!await player.Apply(packages)) return false;
        sceneName=title;
        return true;
    }
    Task Play()=>Play(Lib.Scene);
    async Task Play(Guid? destination)
    {
        if(player==null) throw new IOException("Could not resume.");
        if(player.StartingScene) ShowLoading("Preparing the first frames…",sceneName);
        desktop.RestoreWindow(player.Pid,player.StartingScene);
        await player.Resume(Lib.ResumeSettings(destination));
        playing=true;
        lastBeat=Environment.TickCount64;
        desktop.FocusPlayer(player.Pid);
        if(host.Running) notice=null;
        Hide();
    }
    async void Toggle(object sender,RoutedEventArgs e)
    {
        if(Loading.Visibility==Visibility.Visible) { StopLoading(); return; }
        if(player==null || busy || closing) return;
        confirm=false;
        if(playing) {
            playing=false;
            await Act(async ()=>{
                await desktop.ShowMenu(player.Pid);
                if(closing) return;
                if(!await player.Command(Operation.Pause)) throw new IOException("Could not pause.");
            });
        } else await Act(Play);
    }
    async void Restart(object sender,RoutedEventArgs e)
    {
        if(busy) return;
        if(player!=null && !confirm) {
            confirm=true;
            notice="Restart loses the current session and disables all active mods. Click again to confirm.";
            UpdateStatus();
            return;
        }
        recover=true;
        await Act(Launch);
    }
    void Failed(string reason)
    {
        playing=false;
        recover=true;
        player?.Dispose();
        player=null;
        notice=reason+"   Restart player opens a clean session.";
        Show(); WindowState=WindowState.Normal; Activate();
        Draw();
    }
    async Task Act(Func<Task> action)
    {
        if(busy || closing) return;
        busy=true;
        UpdateStatus();
        try { await action(); }
        catch(Exception e) {
            if(closing) return;
            if(player?.StopRequested==true) Failed("Scene loading stopped.");
            else if(player==null || player.Pending || !player.Frozen)
                Failed(e.Message);
            else notice=e is System.Net.Http.HttpRequestException ? "Connection failed. Check the host." : e.Message;
        } finally {
            Loading.Visibility=Visibility.Collapsed;
            busy=false;
            if(!closing) Draw();
        }
    }
    async void Tick(object sender,EventArgs args)
    {
        if(closing || host==null) return;
        long now=Environment.TickCount64;
        try {
            if(player!=null && !player.Pending) {
                var pulse=player.Tick(playing);
                if(pulse==-1 && playing) { Close(); return; }
                if(pulse<0) Failed("Unity exited unexpectedly.");
                else if(playing) {
                    if(beat!=pulse) { beat=pulse; lastBeat=now; }
                    if(now-lastBeat>8000) Failed("No player heartbeat for eight seconds.");
                    else if(player.Status()==Result.Fault && !busy) {
                        playing=false;
                        await Act(async ()=>{
                            await desktop.ShowMenu(player.Pid);
                            if(closing) return;
                            if(!await player.Command(Operation.Pause) || !await ApplyScene(Array.Empty<Package>()))
                                throw new IOException("The current set could not be stopped.");
                            Lib.SafeMode(); notice="A gameplay error stopped the active set. Re-enable mods individually.";
                        });
                    }
                }
            }
            desktop.Update(player?.Pid??0,playing,ShortStatus(),host.Running,host.InFlight?host.DownloadFraction:null,Lib.ActiveJobs().FirstOrDefault());
            if(!playing && !busy && host.InFlight)
                foreach(var (id,paint) in transferBars) if(host.Progress(id) is {} update) paint(update);
            if(!playing && !busy && renderedTransfer!=host.TransferVersion) {
                renderedTransfer=host.TransferVersion;
                if(page is 1 or 2 or 6) Draw();
                UpdateStatus();
            }
#if MODLAB_VERSIONED
            if(shownCatalog!=host.CatalogVersion && !playing && !busy) {
                shownCatalog=host.CatalogVersion;
                if(page==0 && inspecting==null && tracking==null || page==4) Draw();
            }
#endif
            if(now<nextPoll) return;
            nextPoll=now+(host.Running ? 600 : 2400);
            var target=host;
            var before=Snapshot();
            bool online=target.Online;
            string versionIssue=target.VersionIssue;
            var priorJobs=Lib.ActiveJobs().ToArray();
            await target.Poll();
            if(closing || target!=host) return;
            foreach(var prior in priorJobs) {
                var job=Lib.History.FirstOrDefault(j=>j.Id==prior.Id);
                if(job is { Complete:true,Stage:not "Ready" }) {
                    outcomes.Add(job.Id);
                    notice=Abbreviate(job.Prompt,30)+"   ·   "+job.Stage;
                }
            }
            if(busy) return;
            if(!playing) {
                if(online!=host.Online || versionIssue!=host.VersionIssue || (page is 1 or 2 or 6 && before!=Snapshot())) Draw();
                foreach(var item in Lib.ActiveJobs())
                    if(timers.TryGetValue(item.Id,out var time)) time.Text=Elapsed(item);
            }
            UpdateStatus();
        } catch(Exception e) { if(!closing) Failed(e.Message); }
    }
    Guid? inspecting;
    readonly HashSet<Guid> outcomes=new();
    readonly Dictionary<Guid,TextBlock> timers=new();
    StackPanel section;
    StackPanel Items=>section??Body;
    static string Abbreviate(string text,int limit) {
        if(string.IsNullOrEmpty(text)) return "";
        var value=text.Length<=limit?text:text.Substring(0,limit-1)+"…";
        return value.Replace('\n',' ').Replace('\r',' ').Trim();
    }
    static string Elapsed(Job job) {
        var elapsed=DateTimeOffset.UtcNow-job.Started;
        if(elapsed<TimeSpan.Zero)elapsed=TimeSpan.Zero;
        var left=TimeSpan.FromMinutes(job.Ambition switch {"high"=>30,"mid"=>20,_=>10})-elapsed;
        var clock=((int)elapsed.TotalMinutes).ToString("00")+":"+elapsed.Seconds.ToString("00");
        return clock+(left<=TimeSpan.Zero?" · Finishing":" · "+left.ToString(@"mm\:ss")+" design left");
    }
    string Snapshot()=>string.Join("|",Lib.ActiveJobs().Select(j=>j.Id+":"+j.Stage+":"+j.Activity?.Length+":"+j.Activity?.LastOrDefault()+":"+j.Timeline?.Length+":"+j.Timeline?.Count(s=>s.End==null)))+";"+
        string.Join(",",Lib.Pending.Select(id=>id.ToString()+Lib.Cached(id)))+";"+Lib.History.Count;
    string ShortStatus()
    {
        var lines=new List<string>();
        foreach(var j in Lib.ActiveJobs().OrderBy(j=>j.Started))
            lines.Add(Elapsed(j)+"   "+Abbreviate(j.Prompt,18)+"   ·   "+(host.Online?Abbreviate(j.Stage,31):"Reconnecting…"));
        foreach(var id in Lib.Pending) if(host.Progress(id) is {} transfer)
            lines.Add(transfer.Failed?"Download stopped   ·   Esc to retry":transfer.Stage+(transfer.Total>0?$"   {100*transfer.Received/transfer.Total}%":""));
        int count=Lib.Pending.Count(Lib.Cached);
        if(count>0) lines.Add(count+" awaiting review   ·   Esc to open");
        if(outcomes.Count>0) lines.Add(outcomes.Count+" stopped or declined   ·   Esc for details");
        if(lines.Count>0) return string.Join("\n",lines);
        return notice??"";
    }
    StackPanel Tile(StackPanel parent,Brush accent)
    {
        var stack=new StackPanel{ClipToBounds=true};
        var border=new Border {Background=Fade("#BC213649","#91202A40",23),BorderBrush=Fade("#50467494","#273A4558",45),
            BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Margin=new Thickness(0,0,0,8)};
        border.Child=new Border {BorderBrush=accent,BorderThickness=new Thickness(0),
            Padding=new Thickness(13,9,12,10),CornerRadius=new CornerRadius(11),Child=stack};
        parent.Children.Add(border);
        return stack;
    }
    ComboBox Picker(string[] values,string selected,Func<string,string> title,Action<string> change) {
        var picker=new ComboBox {MinWidth=250,MaxWidth=370,MaxDropDownHeight=275,
            ItemsSource=values.Select(title).ToArray(),SelectedIndex=Array.IndexOf(values,selected),
            Margin=new Thickness(0,0,8,4),FontSize=14};
        picker.SelectionChanged+=(_,_)=>{
            if(picker.SelectedIndex>=0 && values[picker.SelectedIndex]!=selected) change(values[picker.SelectedIndex]);
        };
        return picker;
    }
    Button Small(string label,Func<Task> click,bool primary=false,bool enabled=true) {
        var result=Button(label,click,primary,enabled);
        result.Padding=new Thickness(10,5,10,5);result.Margin=new Thickness(0,0,6,4);result.FontSize=13;
        return result;
    }
    async Task Commit(Guid id,bool enable,bool remove=false,Package reviewed=null)
    {
        var family=Lib.Family(id);
        var next=new Dictionary<Guid,Slot>(Lib.Installed);
        if(remove) next.Remove(family);
        else next[family]=new Slot(id,enable);
        var destination=Lib.ResolveScene(next);
        var packages=Lib.ActiveSet(next,destination);
        bool newMap=false;
        if(enable) {
            var candidate=Lib.Load(id);
            newMap=candidate.Metadata().AddsScene;
            if(reviewed!=null && (candidate.Id!=reviewed.Id || candidate.Json!=reviewed.Json ||
                !candidate.Program.AsSpan().SequenceEqual(reviewed.Program)))
                throw new InvalidDataException("Package changed. Review it again before applying.");
            if(Lib.Conflict(candidate) is string issue) throw new InvalidDataException(issue);
        }
        if(!packages.Select(p=>p.Id).SequenceEqual(Lib.ActiveSet(Lib.Installed).Select(p=>p.Id))) {
            notice="Loading the new set and checking placement…";UpdateStatus();
            if(player!=null && !await ApplyScene(packages)) throw new InvalidDataException("Change rejected. Previous set retained.");
        }
        Lib.Scene=destination;
        Lib.Installed=next;
        if(remove && edit?.From.Family()==family) {edit=null;prompt.Clear();}
        if(enable) Lib.Dismiss(id);
        inspecting=null;
        if(remove) Lib.SetTrash(id,true);
        Lib.Save(); notice=remove?"Moved to Trash.":enable?"Mod enabled.":"Mod disabled.";
        if(newMap) {
            page=5;
            notice=Lib.Scene==family?"Scene updated.":"Map added to Scenes. Select Enter to travel.";
        } else page=1;
    }
    async Task Switch(bool remote,bool pair=false)
    {
        if(pair) await Host.Pair(Clipboard.GetText());
        await SwitchProfile(new Host(remote));
    }
    async Task SwitchProfile(Host target,bool stay=false)
    {
        try {
            if(player!=null && Lib.Active()!=0 && !await ApplyScene(Array.Empty<Package>()))
                throw new IOException("Could not release the current profile.");
            target.Select();
        } catch {target.Dispose();throw;}
        host.Dispose();
        host=target;
        nextPoll=0; notice="Checking connection…"; page=stay?4:0; prompt.Clear();
        tracking=inspecting=null;tabs.Clear();outcomes.Clear();edit=null;filter=null;
        if(player!=null) await RestoreProfile();
    }
    void UpdateStatus()
    {
        if(host==null) return;
        Network.Text=(host.Private?"PRIVATE":host.Remote?"PAIRED":"LOCAL")+(host.VersionIssue!=null?"   UPDATE NEEDED":host.Online?"   ●  ONLINE":"   ○  OFFLINE");
        Network.Foreground=host.Online ? Mint : Sub;
        State.Text=player==null ? (busy?"STARTING":"PLAYER STOPPED") :
            playing ? "PLAYING" : player.Frozen ? "GAME PAUSED" : "SYNCING";
        Feedback.Text=confirm || player==null ? notice : host.Notice??notice??
            (host.Running ? $"{Lib.ActiveJobs().Count()} running   ·   {Lib.Pending.Count(Lib.Cached)} ready   ·   Open Generations for details" : ShortStatus());
        if(string.IsNullOrEmpty(Feedback.Text)) Feedback.Text="Esc to resume";
        Feedback.ToolTip=Feedback.Text;
        Queue.Content=$"◉    {Lib.ActiveJobs().Count()} live    ·    {Lib.Pending.Count} to review"+(host.InFlight?"   ↓":"");
        Recovery.Content=narrow?(confirm?"Yes":"↻"):confirm?"Confirm restart":"Restart player";
        Recovery.ToolTip=confirm?"Confirm restart":"Restart player";
        Queue.IsEnabled=Recovery.IsEnabled=BottomNav.IsEnabled=Navigation.IsEnabled=Actions.IsEnabled=Body.IsEnabled=!busy;
        Resume.IsEnabled=!busy && player!=null;
    }
    Button Button(string text,Func<Task> clicked,bool primary=false,bool enabled=true)
    {
        var b=new Button {Content=text,IsEnabled=enabled};
        AnimateButton(b);
        if(primary) { b.Background=Fade("#82F5CF","#5BCEEB",18); b.Foreground=ColorBrush("#0D3028"); }
        b.Click+=async (_,_)=>{ confirm=false; await Act(clicked); };
        return b;
    }
    void Action(string text,Func<Task> click,bool primary=false,bool enabled=true)=>Actions.Children.Add(Button(text,click,primary,enabled));
    void Text(string content,bool heading=false)
    {
        Items.Children.Add(new TextBlock {Text=content,TextWrapping=TextWrapping.Wrap,
            FontSize=heading?18:15,FontWeight=heading?FontWeights.SemiBold:FontWeights.Normal,
            Foreground=heading?Brushes.White:Sub, Margin=new Thickness(0,0,0,8)});
    }
#if MODLAB_DIRECT
    int shownCatalog;
    bool settingsOpen;
    static string ProviderName(string key)=>key switch {"codex"=>"Codex CLI","claude"=>"Claude CLI","openai"=>"OpenAI API","anthropic"=>"Claude API",_=>"AI host"};
    void GenerationSettings()
    {
        WrapPanel Line(string text) {
            var row=Row();
            row.Margin=new Thickness(0,0,0,10);
            row.Children.Add(new TextBlock {Text=text,Width=82,Foreground=Sub,VerticalAlignment=VerticalAlignment.Center});
            return row;
        }
        void Choice(WrapPanel line,string label,bool selected,System.Action change) {
            var button=Button(label,()=>{change();Lib.Save();return Task.CompletedTask;},selected);
            button.Padding=new Thickness(10,5,10,5);
            button.FontSize=14;
            line.Children.Add(button);
        }
        var ambition=Line("Ambition");
        foreach(var level in new[]{"low","mid","high"})
            Choice(ambition,char.ToUpperInvariant(level[0])+level[1..],Lib.Ambition==level,()=>Lib.Ambition=level);
        Choice(ambition,"Settings  "+(settingsOpen?"−":"+"),settingsOpen,()=>settingsOpen=!settingsOpen);
        ambition.Children.Add(new TextBlock{Text=Lib.Effort+" effort"+(Lib.Fast?"   ·   Fast uses more quota":""),
            Foreground=Sub,FontSize=13,VerticalAlignment=VerticalAlignment.Center});
        Body.Children.Add(new TextBlock {Text=Lib.Ambition switch {
            "low"=>"10 min design limit · Focused changes. Fixes and checks may finish later.",
            "mid"=>"20 min design limit · Balanced scope. Fixes and checks may finish later.",
            _=>"30 min design limit · Complex designs. Fixes and checks may finish later."
        },Foreground=Sub,FontSize=13,Margin=new Thickness(0,0,0,12),TextWrapping=TextWrapping.Wrap});
        var model=host.Engines.FirstOrDefault(e=>e.Provider==Lib.Provider && e.Model==Lib.Model);
        if(host.Online || Lib.Model!=null) {
            var selector=Line("Model");
            Choice(selector,host.LoadingModels?"Finding models…":Lib.Model==null?"Select a model":ProviderName(Lib.Provider)+"   /   "+Lib.Model+"   ▾",false,()=>settingsOpen=!settingsOpen);
            if(!host.LoadingModels && !host.HasModel) selector.Children.Add(this.Line("Choose an available model in Settings.",Amber,13));
        }
        if(!settingsOpen) return;
        var providers=Line("Host");
        foreach(var group in host.Engines.GroupBy(e=>e.Provider))
            Choice(providers,ProviderName(group.Key),Lib.Provider==group.Key,()=>host.Choose(group.First()));
        providers.Children.Add(Small("Refresh",()=>{_=host.Discover();return Task.CompletedTask;},false,host.Online && !host.LoadingModels));
        if(model==null)return;
        var choices=Line("Available");
        choices.Children.Add(Picker(host.Engines.Where(e=>e.Provider==model.Provider).Select(e=>e.Model).ToArray(),
            model.Model,n=>n,name=>{host.Choose(host.Engines.First(e=>e.Model==name && e.Provider==model.Provider));Draw();}));
        var effort=Line("Effort");
        effort.ToolTip="Simple changes and targeted repairs can use less effort. See activity for each attempt.";
        foreach(var item in model.Efforts)
            Choice(effort,item=="xhigh"?"Extra high":char.ToUpperInvariant(item[0])+item[1..],Lib.Effort==item,()=>Lib.Effort=item);
        if(model.Efforts.Length==0) effort.Children.Add(this.Line("Provider default",Sub,13));
        if(model.Estimated) Body.Children.Add(this.Line("Settings estimated from provider defaults. Model access varies by account.",Amber,13));
        var extras=Line("Tools");
        Choice(extras,"Public research",Lib.Research,()=>Lib.Research=!Lib.Research);
        if(model.Fast) Choice(extras,"Fast  ·  higher quota",Lib.Fast,()=>Lib.Fast=!Lib.Fast);
    }
#endif
    void Create()
    {
        if(tracking is Guid tracked) {Monitor(tracked);return;}
        if(inspecting is Guid id) {
            section=Tile(Body,Mint);
            bool installed=IsInstalled(id);
            Heading.Text=installed?"Inspect installed mod":"Review revision";
            if(verifying==id || reviewError!=null) {
                Text(verifying==id?"Checking the signed offline copy…":"Cannot use this revision. "+reviewError);
                if(reviewError!=null && host.Online && Lib.History.FirstOrDefault(j=>j.Id==id) is {Kind:"gameplay"} recoveryJob)
                    Action("Download again",()=>{host.BeginDownload(recoveryJob);return BackToList();},true,!host.Transferring(id));
                Action("Back",BackToList);
                return;
            }
            try {
                var package=reviewedCopy?.Id==id?reviewedCopy:Lib.Load(id,false);
                var meta=package==reviewedCopy?reviewedMeta:package.Verify();
                reviewedCopy=package;reviewedMeta=meta;
                var job=Lib.History.FirstOrDefault(j=>j.Id==id);
                string kind=meta.AddsScene?"New scene":meta.ReplacesScene?"Scene replacement":"Gameplay";
                var overview=new Grid {Margin=new Thickness(0,4,0,10)};
                overview.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                overview.ColumnDefinitions.Add(new ColumnDefinition());
                var image=new StackPanel {Margin=new Thickness(0,0,18,0)};
                Art(image,Lib.Family(id),meta.title,narrow?92:164,revision:job,inline:true);
                overview.Children.Add(image);
                var caption=new StackPanel {VerticalAlignment=VerticalAlignment.Center};
                Grid.SetColumn(caption,1);overview.Children.Add(caption);
                caption.Children.Add(Line(kind+"     /     v"+meta.revision+"     /     "+(package.Program.Length/1048576d).ToString("0.0")+" MiB",Mint,13,true));
                caption.Children.Add(Line(meta.title,Brushes.White,narrow?20:25,true));
                caption.Children.Add(Line((meta.modelIds?.Length>0?meta.modelIds.Length+" models    ·    ":"")+(meta.replaces?.Length??0)+" replacements    ·    "+(meta.uses?.Length??0)+" dependencies",Sub,14));
                if(meta.Direct) caption.Children.Add(Line("✓   Signature verified    ·    Available offline",Blue,12,true));
                section.Children.Add(overview);
                if(!installed && meta.AddsScene) section.Children.Add(Line("Choose Enter in Scenes after applying.",Blue,13));
                if(meta.ReplacesScene) section.Children.Add(Line("Replaces the outdoor playground.",Amber,13));
                string conflict=Lib.Conflict(id,meta);
                if(conflict!=null) section.Children.Add(Line(conflict,Amber,13));
                string primary="Apply v"+meta.revision;
                if(Lib.Installed.TryGetValue(Lib.Family(id),out var old) && old.Id!=id) {
                    if((Lib.History.FirstOrDefault(j=>j.Id==old.Id)?.Revision??0)>meta.revision) primary="Roll back to v"+meta.revision;
                    int prior=Lib.History.FirstOrDefault(j=>j.Id==old.Id)?.Revision??0;
                    string change=prior>meta.revision?"Roll back from":"Update from";
                    section.Children.Add(Line(change+" v"+prior+". Previous versions stay in History.",Blue,13));
                }
                RevisionGallery(section,id,meta);
            Details(section,id,meta,job);
                if(installed) {
                    section.Children.Add(Line("Read-only inspection. Manage this version in Installed Mods.",Blue,13));
                } else Action(primary,()=>Commit(id,true,reviewed:package),true,player!=null && conflict==null);
                TimelineButton(Actions,job);
                ExportButton(Actions,id,meta);
            } catch(Exception e) {Text("Cannot use this revision. "+e.Message);}
            Action("Back",BackToList);
            if(!installed && Lib.Pending.Contains(id)) Action("Dismiss",()=>{Lib.Dismiss(id);notice="Review again from History.";return BackToList();});
            return;
        }
        bool continuing=edit?.Resume!=null;
        bool retry=edit!=null && edit.From.Stage!="Ready" && edit.Parent==edit.From.Parent;
        Heading.Text=edit?.EditingFollowUp==true?"Edit follow-up":edit?.EditingPrompt==true?"Edit prompt":continuing?"Continue draft":
            retry?(edit.Parent!=null?"Retry update":"Retry prompt"):edit!=null?"Update a mod":"Create a mod";
        if(edit!=null) Art(Body,edit.From.Family(),CardData(edit.From.Id)?.title??edit.From.Prompt,62);
        if(edit?.Parent is Guid selected) {
            var source=CardData(selected);
            var saved=Lib.History.FirstOrDefault(j=>j.Id==selected);
            Body.Children.Add(Line(source!=null?source.title+"    v"+source.revision:
                "Source v"+saved?.Revision+"   ·   "+Abbreviate(saved?.Prompt,80),Mint,15,true));
        }
        if(edit!=null && !continuing && !retry) Body.Children.Add(Line("Generate a new revision from this version. Your installed mod stays unchanged until you review and apply the result.",Blue,14));
        if(continuing) {
            if(Lib.Draft(edit.Resume,edit.Parent) is Job priorJob) {
                Body.Children.Add(Line("Saved draft   ·   "+TimeStamp(priorJob),Mint,13,true));
                Body.Children.Add(Line(Abbreviate(priorJob.Prompt,140)));
                Body.Children.Add(Line(edit.EditingPrompt?
                    "Changes to this prompt will guide the saved draft. Leave it unchanged to resume.":
                    edit.EditingFollowUp?
                    "Edit the follow-up below, or clear it to continue this draft without changes.":
                    "Continue from saved work. Leave the box empty to keep the same goal.",Sub,13));
                Body.Children.Add(Line("Describe what should change in the game. Code and review instructions can be declined.",Sub,13));
                Details(Body,priorJob.Id,null,priorJob,true);
            } else Body.Children.Add(Line("Draft unavailable. Refresh History or restore the mod.",Amber));
        } else if(retry) {
            Body.Children.Add(Line(edit.Parent==null?"No draft was saved. Edit the request and try again.":
                "This retry starts from the version above. Your installed mod stays unchanged until Apply.",Sub,13));
        } else if(edit?.From.FollowUp==true && edit.From.Stage!="Ready") {
            Body.Children.Add(Line("This mod is ready. Edit the earlier follow-up to request an update to this version.",Sub,13));
        }
        if(edit==null && Studio.Height>=530) Body.Children.Add(Line("Describe what you want to play. Review the result before it changes your game.",Sub,14));
        var holder=new Grid();
        holder.RowDefinitions.Add(new RowDefinition());
        holder.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var placeholder=new TextBlock {Text=continuing?"Optional changes to this draft…":edit?.Parent==null?
            "Describe a mechanic, scene or change to the game…":"What would you like to change?",
            Foreground=ColorBrush("#9FB0C7"),IsHitTestVisible=false,FontSize=15,Margin=new Thickness(13,12,12,0),TextWrapping=TextWrapping.Wrap};
        var count=new TextBlock {Foreground=Sub,HorizontalAlignment=HorizontalAlignment.Right,
            Margin=new Thickness(0,0,12,7),Text=Counter(),FontSize=12};
        Grid.SetRow(count,1);
        if(prompt.Parent is Grid priorGrid) priorGrid.Children.Remove(prompt);
        holder.Children.Add(prompt);holder.Children.Add(placeholder);holder.Children.Add(count);
        prompt.VerticalAlignment=VerticalAlignment.Top;
        placeholder.Visibility=prompt.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        prompt.TextChanged-=Count;
        prompt.TextChanged+=Count;
        Body.Children.Add(new Border {CornerRadius=new CornerRadius(16),BorderBrush=Fade("#509995","#405274",30),BorderThickness=new Thickness(1),
            Background=Fade("#DA0B1825","#C5162036",40),Child=holder,Margin=new Thickness(0,8,0,14)});
#if MODLAB_DIRECT
        GenerationSettings();
#endif
        if(edit==null) {
            var recent=Lib.History.Where(j=>j.Stage=="Ready" && !Lib.Trash.Contains(j.Family()) && Lib.Cached(j.Id))
                .DistinctBy(j=>j.Family()).Take(3).ToArray();
            Body.Children.Add(Line(recent.Length>0?"Recent mods":"Start with an idea",Mint,13,true));
            var starters=Row();
            foreach(var job in recent) {
                var item=CardData(job.Id);
                if(item!=null) starters.Children.Add(Small((IsInstalled(job.Id)?"Inspect ":"Review ")+item.title,()=>Inspect(job)));
            }
            if(recent.Length==0) foreach(var pair in new[]{
                ("Movement","Let me glide between rooftops using a grappling cable. "),
                ("New scene","Create a new separate scene with a lighthouse on a stormy coast. "),
                ("Tabletop","Build a tabletop strategy game about restoring a flooded city. ")})
                starters.Children.Add(Small(pair.Item1,()=>{if(prompt.Text.Length+pair.Item2.Length+2<=Host.PromptLimit){
                        prompt.AppendText((prompt.Text.Length==0?"":"\n")+pair.Item2);
                        prompt.CaretIndex=prompt.Text.Length;prompt.Focus();
                    }return Task.CompletedTask;}));
        }
        string submit=continuing?"Continue draft":retry?(edit.Parent!=null?"Retry update":"Retry prompt"):
            edit==null?"Generate":"Generate update";
        if(host.Online) Action(submit+"   ↗",async ()=>{
            notice=null;
            var response=await host.Submit(edit?.Submission(prompt.Text)??prompt.Text.Trim(),edit?.Parent,edit?.Resume,edit?.RetryOf);
            nextPoll=0;
            if(response.Complete) {notice=response.Stage;outcomes.Add(response.Id);page=6;generationTab=2;}
            else {
                if(edit!=null) outcomes.Remove(edit.From.Id);
                if(edit?.Resume is Guid previous) outcomes.Remove(previous);
                edit=null;prompt.Clear();page=6;generationTab=0;Scroll.ScrollToTop();
                if(player!=null) await Play();
            }
        },true,
#if MODLAB_VERSIONED
        host.HasModel &&
#endif
        (!continuing || Lib.Draft(edit.Resume,edit.Parent)!=null));
        else Action("Connect to host",()=>{page=4;return Task.CompletedTask;},true);
        if(edit!=null) Action("Cancel edit",()=>{edit=null;prompt.Clear();return Task.CompletedTask;});
    }
    string Counter()=>(Host.PromptLimit-prompt.Text.Length).ToString("N0")+" remaining";
    void Count(object sender,TextChangedEventArgs e)
    {
        if(prompt.Parent is Grid panel) {
            panel.Children[1].Visibility=prompt.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            ((TextBlock)panel.Children[2]).Text=Counter();
        }
    }
    WrapPanel Row()
    {
        var row=new WrapPanel {Margin=new Thickness(0,0,0,section==null?10:1)};
        Items.Children.Add(row);
        return row;
    }
    async Task Enter(Guid? destination)
    {
        if(player==null || Lib.Scene==destination) return;
        if(!await LoadScene(destination)) {
            notice="Could not enter this scene. Check its geometry and spawn point. Previous scene retained.";
            return;
        }
        notice=null;
        await Play(destination);
        Lib.Scene=destination;
        Lib.Save();
    }
    void Scenes()
    {
        Heading.Text="Scenes";
        var maps=new List<(Guid key,Manifest info)>();
        foreach(var pair in Lib.Installed.Where(p=>p.Value.Enabled)) {
            try {
                var info=Lib.Details(pair.Value.Id);
                if(info.AddsScene || info.ReplacesScene) maps.Add((pair.Key,info));
            } catch(Exception) {
                Text("An enabled package is missing or incompatible. Check Installed Mods before travelling.",true);
                return;
            }
        }
        void Destination(Guid? key,Manifest meta) {
            bool here=Lib.Scene==key;
            var accent=here?Mint:Blue;
            var family=key??maps.FirstOrDefault(m=>m.info==meta).key;
            var installed=Lib.Installed.TryGetValue(family,out var entry)?Lib.History.FirstOrDefault(j=>j.Id==entry.Id):null;
            section=ListTile(Body,accent,family,meta?.title??"Outdoor playground",revision:installed,scene:true);
            string status=here?"Current scene":key!=null?"Added scene":meta==null?"Base scene":"Modified playground";
            Header(section,meta?.title??"Outdoor playground",meta?.revision??0,status,accent);
            section.Children.Add(Line(meta?.summary??"Open field with a climbing wall, platforms and movable props."));
            if(!here) Controls(section).Children.Add(Small("Enter",()=>Enter(key),true,player!=null));
        }
        var replacement=maps.FirstOrDefault(p=>p.info.ReplacesScene).info;
        Destination(null,replacement);
        foreach(var map in maps.Where(m=>m.info.AddsScene)) Destination(map.key,map.info);
        Action("Create a scene",()=>{
            if(edit!=null) prompt.Clear();
            edit=null;tracking=inspecting=null;page=0;Scroll.ScrollToTop();
            if(string.IsNullOrWhiteSpace(prompt.Text)) {prompt.Text="Create a new separate scene with ";prompt.CaretIndex=prompt.Text.Length;}
            return Task.CompletedTask;
        },true);
    }
    (int,Guid?,Guid?) drawnView=(-1,null,null);
    TextBox searchInput;
    void Draw()
    {
        #if MODLAB_VERSIONED
        if(page!=4){openBox.Clear();anthropicBox.Clear();}
#endif
        bool focused=prompt.IsKeyboardFocusWithin;
        var oldSearch=Keyboard.FocusedElement as TextBox;
        int caret=oldSearch?.CaretIndex??0;
        bool searchFocused=oldSearch!=null && oldSearch!=prompt && oldSearch.Tag is int owner && owner==page;
        var view=(page,tracking,inspecting);
        bool changed=view!=drawnView;
        drawnView=view;
        if(inspecting==null) {reviewTicket++;verifying=null;reviewError=null;reviewedCopy=null;reviewedMeta=null;}
        section=null;
        Body.Children.Clear(); Actions.Children.Clear();
        composerLabel.Text=edit?.Resume!=null?"Continue":
            edit==null?pages[0]:edit.Parent!=null?"Update":"Retry";
        timers.Clear();
        transferBars.Clear();
        for(int i=0;i<pages.Length;i++) {
            var item=nav[i];
            ((StackPanel)item.Content).Children[1].Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
            item.Background=i==page?Fade("#285578","#18364A",31):Brushes.Transparent;
            item.Foreground=i==page?Mint:Sub;
        }
        Heading.Text=pages[page];
        if(inspecting!=null || tracking!=null || page==0) Create();
        else if(page==7) ModSettings();
        else if(page==6) DrawRequests();
        else if(page==1) Installed();
        else if(page==5) Scenes();
        else if(page==2 || page==3) History(page==3);
        else if(page==4) {
            section=Tile(Body,Mint);
            Text(host.Private?"Private library":host.Remote?"Paired host":"Local host   /   127.0.0.1",true);
            Text(host.VersionIssue??(host.Online?"Connected. Installed mods also work offline.":host.Private?"Offline. Start your server to generate or update mods.":"Start your own server or find one on the local network."));
            if(host.CanStart) Action("Start local server",()=>{ host.Start(); nextPoll=0; return Task.CompletedTask; },true);
#if MODLAB_VERSIONED
            DrawPrivateServer();
            section=Tile(Body,Sub);
            Text($"ModLab v{LocalProof.Release}   /   Game {Package.Version[..8]}",true);
            Text(host.Online?"App and server match. Mod revisions are shown in Installed Mods.":"App updates keep the same mod library. Mod revisions are managed separately.");
#endif
            section=Tile(Body,Sub);
            Text("Private pairing",true);
            Text("Only pair with a trusted host. Pairing trusts its mod signing key for this profile. Switching closes current mods and opens a separate library.");
            if(host.Remote || host.Private) Action("Use local",()=>Switch(false));
            if(!host.Remote && Host.Saved) Action("Use saved",()=>Switch(true));
            #if MODLAB_VERSIONED
            if(changed && IsLoaded && !privateServer.Shared) _=ScanNetwork();
            LocalHosts();
#else
            Action("Paste invite",()=>Switch(true,true));
#endif
#if MODLAB_PRISM
            var creditBox=new Expander{Header="Rendering technology",Foreground=Sub,Margin=new Thickness(0,8,0,0)};
            Body.Children.Add(creditBox);
            section=new StackPanel{Margin=new Thickness(12)};creditBox.Content=section;
#if MODLAB_AURORA
            Text("Graphics credits",true);
            Text("NVIDIA® RTX Path Tracing with NVIDIA Donut shaders. Optional on DirectX 12 with DXR 1.1.");
#else
            Text("Prism   /   Graphics credits",true);
#endif
            Text("NVIDIA® DLSS Super Resolution and Ray Reconstruction via NVIDIA NGX. Available to compatible effects on supported GeForce RTX GPUs.");
#endif
        }
        UpdateStatus();
        if(changed) Reveal(ContentArea); else if(page is 0 or 4) Reveal(Body);
        if(searchFocused && searchInput!=null && searchInput.Tag is int currentPage && currentPage==page) {
            searchInput.Focus();searchInput.CaretIndex=Math.Min(caret,searchInput.Text.Length);
        }
        if(focused && page==0 && inspecting==null && tracking==null) prompt.Focus();
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace ModLab;

internal partial class Panel
{
    Guid? tracking;
    int laneFilter;
    int previousPage;
    double previousScroll;
    string detail="Play";
    int renderedTransfer;
    readonly Dictionary<Guid,string> tabs=new();
    bool narrow=>Studio.Width<980;

    static Brush Fade(string a,string b,double angle=0)=>new LinearGradientBrush(
        (Color)ColorConverter.ConvertFromString(a),(Color)ColorConverter.ConvertFromString(b),angle);
    static void Reveal(FrameworkElement control) {
        if(!SystemParameters.ClientAreaAnimation || !control.IsLoaded) return;
        Materialize(control);
    }

    void Remember() {
        previousPage=page;
        previousScroll=Scroll.VerticalOffset;
    }
    Task BackToList() {
        page=previousPage;
        inspecting=tracking=null;
        Scroll.ScrollToVerticalOffset(previousScroll);
        return Task.CompletedTask;
    }
    Task Track(Job job) {
        if(inspecting==null) Remember();
        laneFilter=0;
        tracking=job.Id;
        inspecting=null;
        page=6;
        Scroll.ScrollToTop();
        return Task.CompletedTask;
    }
    void Monitor(Guid id) {
        Heading.Text="Worker timeline";
        var job=Lib.History.FirstOrDefault(j=>j.Id==id);
        Action("Back",BackToList);
        if(job==null) {Text("This request is no longer available.");return;}
        var panel=Tile(Body,Blue);
        Header(panel,Abbreviate(job.Prompt,84),job.Revision,job.Complete?"Recorded timeline":Elapsed(job),Blue,job.Complete?null:job);
        panel.Children.Add(Line(job.Stage,Brushes.White,15,true));
        if(job.Complete && job.Stage!="Ready")
            foreach(var note in (job.Activity??[]).Where(a=>a.StartsWith("Stopped during ") || a.StartsWith("Saved work · ")))
                panel.Children.Add(Line(note,Sub,13));
        panel.Children.Add(Line(SettingsSummary(job)+"    /    "+TimeStamp(job),Sub,13));
        Chart(panel,job);
        TransferBar(panel,job);
        if(!job.Complete) Action("Cancel generation",()=>host.Cancel(id),false,host.Online && job.Stage!="Cancelling");
        else if(job.Stage=="Ready") Action(IsInstalled(id)?"Inspect":Lib.Cached(id)?"Review":"Download",()=>Inspect(job),true,!host.Transferring(id) && (Lib.Cached(id)||host.Online));
        else RetryActions(Actions,job);
        var below=Tile(Body,Sub);
        Details(below,id,null,job,true);
    }
    static string TimeAt(long ms)=>$"{ms/60000:00}:{ms/1000%60:00}";
    void Chart(StackPanel target,Job job,bool compact=false) {
        var spans=(job.Timeline??[]).Where(x=>x!=null && x.Role!=null && x.Task!=null && x.Start>=0).Take(512)
            .Select(s=>s.Role=="Studio"?s with {Role="3D preview"}:s).ToArray();
        if(spans.Length==0) {
            target.Children.Add(Line(job.Complete?"No worker timeline was recorded for this version.":"Waiting for the first worker…",Sub,13));
            return;
        }
        long now=Math.Max(1,spans.Max(x=>x.End??x.Start));
        if(!job.Complete) now=Math.Max(now,(long)(DateTimeOffset.UtcNow-job.Started).TotalMilliseconds);
        if(!compact) {
            static bool Designer(AgentSpan s)=>s.Role is "Gameplay author" or "Environment author" or "UI author" or "Shader author" or "Main modAI" or "Art director";
            var filters=Controls(target);
            void Filter(string label,int index) {
                filters.Children.Add(Small(label,()=>{laneFilter=index;return Task.CompletedTask;},laneFilter==index));
            }
            Filter("All workers",0);
            Filter("Authors",1);
            Filter("3D modelers",2);
            Filter("Checks & tools",3);
            spans=spans.Where(s=>laneFilter switch {
                1=>Designer(s),2=>s.Role=="3D artist",3=>!Designer(s) && s.Role!="3D artist",_=>true
            }).ToArray();
            if(spans.Length==0) {target.Children.Add(Line("No recorded work in this group.",Sub,13));return;}
        }
        var lanes=new List<List<AgentSpan>>();
        foreach(var span in spans.OrderBy(x=>x.Start)) {
            var lane=lanes.FirstOrDefault(row=>row[0].Role==span.Role && row[0].Subject==span.Subject && row.Last().End<=span.Start);
            if(lane==null) {lane=new();lanes.Add(lane);}
            lane.Add(span);
        }
        int active=job.Complete?0:spans.Count(x=>!x.End.HasValue);
        var legend=Line((job.Complete?lanes.Count+" lanes":active+(host.Online?" working":" last active"))+
            "     /     "+TimeAt(now)+(compact?"":"     ·     "+spans.Length+" events"),Mint,13,true);
        legend.Margin=new Thickness(0,12,0,7);
        target.Children.Add(legend);
        if(compact) {
            if(!strips.TryGetValue(job.Id,out var strip)) {
                foreach(var key in strips.Keys.Where(key=>!Lib.ActiveJobs().Any(activeJob=>activeJob.Id==key)).ToArray())
                    strips.Remove(key);
                strips[job.Id]=strip=new ActivityStrip();
            }
            if(strip.Parent is StackPanel prior) prior.Children.Remove(strip);
            strip.Set(job);
            target.Children.Add(strip);
            return;
        }
        var layout=new List<Action>();
        var labels=new List<Action>();
        var ordered=lanes.OrderBy(row=>row[0].Start);
        foreach(var lane in ordered.Take(compact?Math.Max(3,active):lanes.Count)) {
            var latest=lane.Last();
            bool live=!job.Complete && latest.End==null;
            string who=latest.Role+(string.IsNullOrEmpty(latest.Subject)?"":"  /  "+latest.Subject);
            Brush ink=latest.Role switch {
                "3D artist" or "Texture artist" or "Cover artist" or "3D preview" or "Blender"=>ColorBrush("#C2A1FF"),
                "Main modAI" or "Art director" or "Gameplay author" or "Environment author" or "UI author" or "Shader author"=>ColorBrush("#76C9FF"),
                "Screener" or "Code reviewer" or "Model reviewer" or "Art reviewer" or "Visual reviewer"=>ColorBrush("#FFC47F"),
                _=>Mint
            };
            var row=new Grid {Margin=new Thickness(0,0,0,compact?2:5)};
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(compact?112:184)});
            row.ColumnDefinitions.Add(new ColumnDefinition());
            if(!compact) row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(narrow?145:218)});
            string shortName=compact && latest.Role=="3D artist"?latest.Subject:who;
            var label=Line(shortName,live?Brushes.White:Sub,compact?12:13,live);
            label.TextTrimming=TextTrimming.CharacterEllipsis;label.TextWrapping=TextWrapping.NoWrap;
            label.ToolTip=latest.Role=="3D preview"?
                who+"   ·   Blender renders the finished mesh from several angles for inspection.":who;
            row.Children.Add(label);
            var bars=new Canvas {Height=compact?7:12,ClipToBounds=true,Background=ColorBrush("#15A3C7ED"),VerticalAlignment=VerticalAlignment.Center};
            Grid.SetColumn(bars,1);row.Children.Add(bars);
            for(int tick=1;tick<5;tick++) {
                var rule=new Rectangle{Width=1,Height=bars.Height,Fill=ColorBrush("#34C1DFFF")};
                int marker=tick;
                bars.SizeChanged+=(_,_)=>Canvas.SetLeft(rule,bars.ActualWidth*marker/5);
                bars.Children.Add(rule);
            }
            foreach(var span in lane) {
                var end=span.End??now;
                var bar=new Rectangle {RadiusX=3,RadiusY=3,Height=bars.Height,
                    Fill=span.Result=="failed"?ColorBrush("#FF817D"):ink,Opacity=span.End==null?1:.7,
                    ToolTip=who+"   ·   "+span.Task+"\n"+TimeAt(span.Start)+" – "+TimeAt(end)+"    "+(span.Result??(job.Complete?"stopped":"working"))};
                bars.Children.Add(bar);
                void Position() {
                    double x=Math.Max(0,Math.Min(bars.ActualWidth-3,bars.ActualWidth*span.Start/now));
                    Canvas.SetLeft(bar,x);
                    bar.Width=Math.Max(3,bars.ActualWidth*(span.End??now)/now-x);
                }
                bars.SizeChanged+=(_,_)=>Position();
                if(!job.Complete && seenBars.Add((job.Id,span.Id))) {
                    Materialize(bar);
                    if(span==lane[0])Materialize(row);
                }
                layout.Add(Position);
                if(span.End==null && !job.Complete && SystemParameters.ClientAreaAnimation)
                    bar.BeginAnimation(OpacityProperty,new DoubleAnimation(.65,1,TimeSpan.FromSeconds(.9)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever});
            }
            if(!compact) {
                var duration=TimeAt(lane.Sum(x=>Math.Max(0,(x.End??now)-x.Start)));
                var caption=Line((live?"●   ":latest.Result=="failed"?"!   ":latest.Result=="cancelled" || latest.End==null?"×   ":"✓   ")+duration+"   "+(lane.Count>1 && !live?lane.Count+" tasks":latest.Task),
                    live?ink:latest.Result=="failed"?Amber:Sub,12);
                caption.Margin=new Thickness(12,2,0,2);caption.TextWrapping=TextWrapping.NoWrap;
                caption.TextTrimming=TextTrimming.CharacterEllipsis;caption.ToolTip=duration+" total   ·   "+latest.Task+"   ·   "+(latest.Result??"working");
                Grid.SetColumn(caption,2);row.Children.Add(caption);
                if(live) labels.Add(()=>caption.Text="●   "+TimeAt(lane.Sum(x=>Math.Max(0,(x.End??now)-x.Start)))+"   "+latest.Task);
            }
            target.Children.Add(row);
        }
        if(!job.Complete && SystemParameters.ClientAreaAnimation) {
            long last=0;
            void Tick(object sender,EventArgs args) {
                if(!legend.IsVisible || Environment.TickCount64-last<30)return;
                last=Environment.TickCount64;
                var prior=now;
                now=Math.Max(now,(long)(DateTimeOffset.UtcNow-job.Started).TotalMilliseconds);
                foreach(var place in layout)place();
                if(prior/1000==now/1000)return;
                legend.Text=active+(host.Online?" working":" last active")+"     /     "+TimeAt(now)+"    ·    "+spans.Length+" events";
                foreach(var update in labels)update();
            }
            legend.Loaded+=(_,_)=>CompositionTarget.Rendering+=Tick;
            legend.Unloaded+=(_,_)=>CompositionTarget.Rendering-=Tick;
        }
        if(!compact) target.Children.Add(Line("00:00     ·     Totals per lane. Hover for individual tasks     ·     "+TimeAt(now),Sub,12));
    }

    readonly Dictionary<Guid,Action<Host.Transfer>> transferBars=new();
    void TransferBar(StackPanel panel,Job job) {
        if(host.Progress(job.Id) is not {} state) return;
        var text=Line(state.Stage,state.Failed?Amber:Mint,13,true);
        panel.Children.Add(text);
        if(state.Failed) return;
        var scale=new ScaleTransform(.012,1);
        var fill=new Border{CornerRadius=new CornerRadius(3),Background=Fade("#3A95FC","#6EFFCE"),RenderTransform=scale};
        // Preserve focus and click targets while individual chunks arrive.
        long painted=-1;
        void Paint(Host.Transfer progress) {
            if(progress.Received==painted || progress.Total==0 || progress.Failed) return;
            painted=progress.Received;
            var portion=(double)painted/progress.Total;
            text.Text=progress.Stage+$"    {portion:P0}   ·   {painted/1048576d:0.0} / {progress.Total/1048576d:0.0} MiB";
            scale.ScaleX=Math.Max(.012,portion);
        }
        transferBars[job.Id]=Paint;
        Paint(state);
        panel.Children.Add(new Border{Margin=new Thickness(0,6,0,7),Height=6,Background=ColorBrush("#324760"),CornerRadius=new CornerRadius(3),Child=fill});
    }

    void QueueClick(object sender,RoutedEventArgs args) {
        if(host==null || busy) return;
        tracking=inspecting=null;
        page=6;
        generationTab=Lib.ActiveJobs().Any()?0:Lib.Pending.Count>0?1:outcomes.Count>0?2:0;
        Scroll.ScrollToTop();
        Draw();
    }
}

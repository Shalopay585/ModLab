using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ModLab;

// Keep keyboard focus out of folded content, including during the exit transition.
internal sealed class FoldPanel:Decorator
{
    static readonly DependencyProperty AmountProperty=DependencyProperty.Register("Amount",typeof(double),
        typeof(FoldPanel),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty OpenProperty=DependencyProperty.Register(nameof(Open),typeof(bool),
        typeof(FoldPanel),new PropertyMetadata(false,(d,e)=>((FoldPanel)d).SetOpen((bool)e.NewValue)));
    public bool Open {get=>(bool)GetValue(OpenProperty);set=>SetValue(OpenProperty,value);}
    public FoldPanel(){IsEnabled=false;}
    void SetOpen(bool open) {
        IsEnabled=open;
        var from=(double)GetValue(AmountProperty);
        double to=open?1:0;
        SetValue(AmountProperty,to);
        if(!IsLoaded || !SystemParameters.ClientAreaAnimation)return;
        BeginAnimation(AmountProperty,new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(260)){
            EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
    }
    protected override Size MeasureOverride(Size available) {
        var size=base.MeasureOverride(new Size(available.Width,double.PositiveInfinity));
        double amount=(double)GetValue(AmountProperty);
        if(Child!=null)Child.Opacity=amount;
        return new Size(size.Width,amount*size.Height);
    }
    protected override Size ArrangeOverride(Size size) {
        Child?.Arrange(new Rect(0,0,size.Width,Child.DesiredSize.Height));
        return size;
    }
}

// Use the job clock between snapshots. Never advance stored history.
internal sealed class ActivityStrip:FrameworkElement
{
    static readonly Brush[] Palette={Brushes.Aquamarine,Brushes.LightSkyBlue,Brushes.Plum,Brushes.PeachPuff};
    readonly Dictionary<int,(double from,double to,long changed)> transitions=new();
    double fromRows,toRows;
    long changedRows,previousFrame;
    double VisibleRows(long clock) {
        if(!SystemParameters.ClientAreaAnimation || job.Complete)return toRows;
        double remaining=1-Math.Clamp((clock-changedRows)/400d,0,1);
        return toRows+(fromRows-toRows)*remaining*remaining*remaining;
    }
    Job job;
    AgentSpan[][] lanes=[];
    public ActivityStrip() {
        Height=24;ClipToBounds=true;
        Loaded+=(_,_)=>{if(SystemParameters.ClientAreaAnimation) CompositionTarget.Rendering+=Tick;};
        Unloaded+=(_,_)=>CompositionTarget.Rendering-=Tick;
    }
    void Tick(object sender,EventArgs args) {
        long clock=Environment.TickCount64;
        if(IsVisible && job!=null && !job.Complete && lanes.Length>0 && clock-previousFrame>=30) {
            previousFrame=clock;
            InvalidateVisual();
        }
    }
    public void Set(Job current) {
        if(ReferenceEquals(job,current)) return;
        if(job?.Id!=current?.Id) {
            transitions.Clear();
            fromRows=toRows=0;
        }
        job=current;
        var rows=new List<List<AgentSpan>>();
        foreach(var span in (current?.Timeline??[]).Take(512).OrderBy(x=>x.Start)) {
            var lane=rows.FirstOrDefault(r=>r[0].Role==span.Role && r[0].Subject==span.Subject && r[^1].End<=span.Start);
            if(lane==null) {lane=[];rows.Add(lane);}
            lane.Add(span);
        }
        lanes=rows.Select(r=>r.ToArray()).ToArray();
        if(job!=null && toRows!=lanes.Length) {
            long clock=Environment.TickCount64;
            fromRows=VisibleRows(clock);
            toRows=lanes.Length;
            changedRows=clock;
        }
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc) {
        if(lanes.Length==0 || ActualWidth<=0 || ActualHeight<=0) return;
        double now=job.Complete?1:Math.Max(1,(DateTimeOffset.UtcNow-job.Started).TotalMilliseconds);
        foreach(var row in lanes)now=Math.Max(now,row[^1].End??row[^1].Start);
        long clock=Environment.TickCount64;
        double visible=Math.Max(1,VisibleRows(clock));
        double h=Math.Min(5,ActualHeight/visible);
        for(int i=0;i<lanes.Length;i++) foreach(var span in lanes[i]) {
            double x=ActualWidth*span.Start/now;
            double end=span.End??now;
            double a=1;
            if(!job.Complete && SystemParameters.ClientAreaAnimation) {
                if(!transitions.TryGetValue(span.Id,out var state)) state=(span.Start,span.End??-1,clock);
                if(state.to<0 && span.End!=null) state=(now,span.End.Value,clock);
                transitions[span.Id]=state;
                a=1-Math.Pow(1-Math.Clamp((clock-state.changed)/380d,0,1),3);
                end=state.from+(end-state.from)*a;
            }
            var brush=span.Result=="failed"?Brushes.Salmon:Palette[span.Role switch {
                "3D artist" or "Blender" or "Studio" or "3D preview"=>2,"Gameplay author" or "Main modAI" or "UI author"=>1,
                "Art reviewer" or "Visual reviewer" or "Code reviewer"=>3,_=>0}];
            dc.PushOpacity((span.End.HasValue?.72:1)*a);
            dc.DrawRoundedRectangle(brush,null,new Rect(x,(ActualHeight-h*visible)/2+i*h,
                Math.Max(1,ActualWidth*end/now-x),h),h*.35,h*.35);
            dc.Pop();
        }
    }
}

internal partial class Panel
{
    readonly Dictionary<Guid,ActivityStrip> strips=new();
    readonly HashSet<(Guid,int)> seenBars=new();
    static DoubleAnimation Flow(double from,double to,double ms=270)=>new(from,to,TimeSpan.FromMilliseconds(ms)) {
        EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
    static void Materialize(FrameworkElement control) {
        if(!SystemParameters.ClientAreaAnimation) return;
        // Reveal inside the measured slot. Translating a whole page also moved its
        // bottom buttons underneath the window footer.
        control.BeginAnimation(OpacityProperty,Flow(0,control.Opacity));
    }
    void AnimateButton(Button button) {
        if(!SystemParameters.ClientAreaAnimation) return;
        var scale=new ScaleTransform();
        button.RenderTransform=scale;
        button.RenderTransformOrigin=new Point(.5,.5);
        void Move(double to) {
            foreach(var p in new[]{ScaleTransform.ScaleXProperty,ScaleTransform.ScaleYProperty}) {
                var value=(double)scale.GetValue(p);
                scale.SetValue(p,to);
                scale.BeginAnimation(p,Flow(value,to,185));
            }
        }
        var light=new RadialGradientBrush(Color.FromArgb(60,185,238,255),Color.FromArgb(0,145,200,255)) {
            RadiusX=.64,RadiusY=1.1,Opacity=0};
        button.MouseEnter+=(_,_)=>{
            if(button.Template?.FindName("Shine",button) is Border shine) shine.Background=light;
            light.BeginAnimation(Brush.OpacityProperty,new DoubleAnimation(1,TimeSpan.FromMilliseconds(180)));
            Move(.99);
        };
        button.MouseMove+=(_,e)=>{
            var p=e.GetPosition(button);
            light.Center=light.GradientOrigin=new Point(p.X/Math.Max(1,button.ActualWidth),p.Y/Math.Max(1,button.ActualHeight));
        };
        button.MouseLeave+=(_,_)=>{
            light.BeginAnimation(Brush.OpacityProperty,new DoubleAnimation(0,TimeSpan.FromMilliseconds(240)));
            Move(1);
        };
        button.PreviewMouseDown+=(_,_)=>Move(.965);
        button.PreviewMouseUp+=(_,_)=>Move(button.IsMouseOver?.99:1);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace ModLab;

internal partial class Panel
{
    int Columns=>Studio.Width>=1580?4:Studio.Width>=1240?3:Studio.Width>=900?2:1;
    bool list,allAttempts,sortTitle;
    int outcome,period,installedFilter;
    readonly string[] searches={"","","","","","",""};
    Guid? trashChoice;
    readonly Dictionary<Guid,ImageSource> covers=new();
    ImageSource Landscape(Guid family,string label,Job revision=null) {
        var job=revision??Lib.History.Where(j=>j.Family()==family && j.Stage=="Ready" && Lib.Cached(j.Id)).MaxBy(j=>j.Revision);
        if(job!=null && File.Exists(Lib.Cover(job.Id))) {
            if(covers.TryGetValue(job.Id,out var saved) && saved is BitmapImage) return saved;
            try {
                var path=Lib.Cover(job.Id);
                if(new FileInfo(path).Length is >32 and <=6291456) {
                    byte[] bytes=File.ReadAllBytes(path);
                    if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))==CardData(job.Id)?.coverHash) {
                        using var stream=new MemoryStream(bytes);
                        var imageData=new BitmapImage();
                        imageData.BeginInit();imageData.CacheOption=BitmapCacheOption.OnLoad;
                        imageData.StreamSource=stream;
                        // Bound the longest side even for tall legacy covers.
                        int w=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16,4));
                        int h=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20,4));
                        if(w<1 || h<1 || w>4096 || h>4096 || (long)w*h>4194304)throw new InvalidDataException();
                        if(w>=h) imageData.DecodePixelWidth=Math.Min(w,900);
                        else imageData.DecodePixelHeight=Math.Min(h,900);
                        imageData.EndInit();imageData.Freeze();
                        if(covers.Count>=128)covers.Clear();
                        return covers[job.Id]=imageData;
                    }
                }
            } catch(Exception) { /* Revert to the offline illustration. */ }
        }
        if(covers.TryGetValue(family,out var prior) && prior is DrawingImage) return prior;
        int seed=family.ToByteArray()[1];
        var rng=new Random(family.GetHashCode());
        string subject=(label??"").ToLowerInvariant();
        bool Has(params string[] keys)=>keys.Any(subject.Contains);
        bool water=Has("water","wave","ocean","lake","river","tide","boat","sea ","вода");
        bool board=Has("meridian","zone","dice","estate","board","table","trade","exclusion");
        bool light=Has("light","solstice","sun","ray","dawn","fire");
        bool alpine=family==Guid.Empty || Has("park","playground","mountain","island","valley","forest","world");
        int kind=water?0:board?1:alpine?2:light?3:4+seed%3;
        var palette=new[]{
            ("#082650","#26BBD4","#FFE9AD","#063363"),("#191C39","#D18A50","#FFF3A1","#301A30"),
            ("#16334B","#88D9C4","#FAE6A0","#12354A"),("#46396D","#FA9663","#FFF2BB","#422349"),
            ("#231646","#B477E7","#F19DFD","#382458"),("#352340","#CE536A","#FFC770","#492343"),
            ("#112764","#357ADE","#79F8FB","#0F2950")};
        var (night,haze,glow,dusk)=palette[kind];
        var sky=ColorBrush(haze);
        var dark=ColorBrush("#081622");
        var ink=ColorBrush(dusk);
        var sun=ColorBrush(glow);
        var drawing=new DrawingGroup();
        using(var d=drawing.Open()) {
            d.PushClip(new RectangleGeometry(new Rect(0,0,640,200)));
            void Box(double x,double y,double w,double h,Brush fill)=>d.DrawRectangle(fill,null,new Rect(x,y,w,h));
            void Path(string data,Brush fill)=>d.DrawGeometry(fill,null,Geometry.Parse(data));
            void Line(double x,double y,double X,double Y,double stroke,Brush colour)=>d.DrawLine(new Pen(colour,stroke),new Point(x,y),new Point(X,Y));
            Box(0,0,640,200,Fade(night,haze,83));
            int sx=380+seed%98,sy=69+seed%29;
            for(int i=0;i<65;i++){
                double x=rng.Next(640),y=rng.Next(98);
                d.PushOpacity(.15+.55*rng.NextDouble());
                d.DrawEllipse(sun,null,new Point(x,y),.9,.9);
                d.Pop();
            }
            var halo=new RadialGradientBrush((Color)ColorConverter.ConvertFromString(glow),Colors.Transparent);
            d.PushOpacity(.65);
            d.DrawEllipse(halo,null,new Point(sx,sy),190,165);
            d.Pop();
            d.DrawEllipse(sun,null,new Point(sx,sy),40,40);
            for(int i=0;i<9;i++) {
                int y=rng.Next(52,110),x=rng.Next(500);
                d.PushOpacity(.24); Box(x,y,rng.Next(25,165),rng.Next(1,4),sun); d.Pop();
            }
            for(int layer=0;layer<3;layer++){
                d.PushOpacity(.28+layer*.15);
                if(kind>=3 || board) {
                    for(int x=-10;x<640;) {
                        int w=rng.Next(10,53),y=rng.Next(70,133)+layer*13;
                        if(Math.Abs(x-sx)<60) y+=30;
                        Box(x,y,w,200,ink);
                        if(w>20) Box(x+3,y-6,11,6,ink);
                        if(x%3==0) Line(x+6,y-22,x+6,y,1,ink);
                        for(int n=0;n<w-6;n+=8) if(rng.Next(3)==0) Box(x+n+3,y+9,4,2,sun);
                        x+=w;
                    }
                } else {
                    var ridge=new StreamGeometry();
                    using(var c=ridge.Open()){
                        c.BeginFigure(new Point(-5,200),true,true);
                        for(int x=-5;x<665;x+=13) {
                            double y=88+17*layer+18*Math.Sin(x/62d+layer+seed)+rng.Next(-8,8);
                            if(alpine) y-=.17*Math.Abs(x-340);
                            c.LineTo(new Point(x,y),true,false);
                        }
                        c.LineTo(new Point(665,200),true,false);
                    }
                    d.DrawGeometry(ink,null,ridge);
                }
                d.Pop();
            }
            if(water){
                Box(0,116,640,90,Fade("#28A3BD",dusk,90));
                for(int i=0;i<160;i++){
                    int y=rng.Next(117,199);
                    d.PushOpacity(.2+.45*rng.NextDouble());
                    Box(rng.Next(640),y,rng.Next(8,55),rng.Next(1,3),rng.Next(3)==0?sky:ink);
                    Box(sx+rng.Next(-39,35),y,rng.Next(3,16),1,sun);d.Pop();
                }
                Path("M213 122 L328 122 307 139 229 139 Z M273 25 L273 115 212 115 Z M280 52 L320 115 280 115 Z",dark);
                Line(276,18,276,125,3,dark);Line(209,122,327,122,2,sun);
                Path("M0 155 Q85 130 160 170 T314 169 T494 155 T660 159 L660 202 H0Z",Fade("#164B79","#0A122C",90));
                Path("M0 181 Q99 140 205 180 T440 174 T650 185 L650 210 H0Z",dark);
            } else if(alpine) {
                Path("M0 95 L100 72 216 150 338 173 466 148 650 90 V200 H0Z",ink);
                for(int i=0;i<39;i++){
                    int x=rng.Next(640),h=rng.Next(20,104);
                    if(x>230 && x<440) continue;
                    d.PushTransform(new TranslateTransform(x,178-Math.Abs(x-320)*.16));
                    d.PushTransform(new ScaleTransform(h/82d,h/82d));
                    Path("M0 -80 L-14 -42 H-7 L-20 -22 H-11 L-26 2 H26 L11 -22 H20 L7 -42 H14 Z",dark);
                    d.Pop();d.Pop();
                }
                Path("M0 142 L153 133 370 182 530 153 660 125 V202 H0Z",dark);
                Path("M255 200 L350 179 324 169 381 164 340 171 373 181 340 200Z",sky);
            } else {
                if(board) {
                    Path("M136 165 H237 L223 128 216 39 H174 L154 127Z M267 162 H330 L310 87 305 72 H288Z",dark);
                    Line(174,38,217,38,4,sun);
                    for(int i=0;i<7;i++)Line(166+i*8,135,181+i*5,45,1,ink);
                    Path("M394 184 L429 53 466 184 H454 L428 88 406 184 Z M388 90 H470 L428 81Z M397 71 H459 L428 64Z",dark);
                    Line(0,33,388,90,1,dark);Line(470,90,640,113,1,dark);
                } else {
                    for(int i=0;i<7;i++) {
                        int x=72+i*46,y=35+i*12;
                        Box(x,y,29,180,dark);
                        Box(x+29,y,4,180,sun);
                        Path($"M{x} {y} l27 -18 28 0 -26 18 Z",ink);
                        Box(x+5,y+10,3,64,ink);
                    }
                }
                Path("M0 139 H232 L444 175 640 122 V200 H0Z",dark);
                for(int i=0;i<9;i++)Line(434,155,i*91,201,1,ink);
            }
            d.Pop();
        }
        var image=new DrawingImage(drawing);
        image.Freeze();
        if(covers.Count>=128) covers.Clear();
        return covers[family]=image;
    }
    void Art(StackPanel target,Guid family,string title,double height,bool muted=false,Job revision=null,bool inline=false) {
        var source=Landscape(family,title,revision);
        var bitmap=source as BitmapSource;
        // Preserve the full composition, including square artwork from earlier releases.
        double aspect=bitmap==null?1.5:bitmap.PixelWidth/(double)bitmap.PixelHeight;
        double width=height*Math.Clamp(aspect,.8,1.65);
        var artwork=new ImageBrush(source) {
            Stretch=bitmap==null?Stretch.UniformToFill:Stretch.Uniform,
            AlignmentX=AlignmentX.Center,AlignmentY=AlignmentY.Center
        };
        var frame=new Border{Height=height,MaxWidth=width,Opacity=muted?.55:1,
            HorizontalAlignment=inline?HorizontalAlignment.Left:HorizontalAlignment.Stretch,
            Width=inline?width:double.NaN,Background=artwork,CornerRadius=new CornerRadius(11),
            Margin=inline?new Thickness(0):new Thickness(0,4,0,9),ToolTip="Mod cover   ·   "+title};
        if(SystemParameters.ClientAreaAnimation) {
            frame.MouseEnter+=(_,_)=>artwork.BeginAnimation(Brush.OpacityProperty,Flow(.84,1,230));
        }
        target.Children.Add(frame);
    }

    StackPanel ListTile(StackPanel parent,Brush tint,Guid id,string name,bool muted=false,Job revision=null,bool scene=false) {
        var tile=Tile(parent,tint);
        var parentGrid=new Grid();
        parentGrid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        parentGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var left=new StackPanel {Margin=new Thickness(0,2,scene?20:14,2)};
        Art(left,id,name,scene?(narrow?88:156):(narrow?58:92),muted,revision,true);
        var body=new StackPanel{VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(body,1);
        parentGrid.Children.Add(left);parentGrid.Children.Add(body);
        tile.Children.Add(parentGrid);
        return body;
    }

    void Search(string title) {
        var line=Row();
        var input=new TextBox{Text=searches[page],Width=narrow?175:255,Background=Brushes.Transparent,
            Foreground=Brushes.White,CaretBrush=Brushes.White,Padding=new Thickness(9,6,9,6),
            BorderThickness=new Thickness(0),ToolTip=title};
        input.Tag=page;searchInput=input;
        System.Windows.Automation.AutomationProperties.SetName(input,title);
        void Apply(){searches[page]=input.Text.Trim();Draw();Scroll.ScrollToTop();}
        input.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;Apply();}};
        input.TextChanged+=(_,_)=>searches[page]=input.Text;
        var searchbox=new Grid();
        searchbox.Children.Add(input);
        var hint=Line(narrow?"Search…":title,Sub,13);
        hint.IsHitTestVisible=false;
        hint.Margin=new Thickness(11,7,2,5);
        hint.Visibility=input.Text==""?Visibility.Visible:Visibility.Hidden;
        input.TextChanged+=(_,_)=>hint.Visibility=input.Text==""?Visibility.Visible:Visibility.Hidden;
        searchbox.Children.Add(hint);
        line.Children.Add(new Border{CornerRadius=new CornerRadius(9),Background=ColorBrush("#A4091625"),
            BorderThickness=new Thickness(1),BorderBrush=ColorBrush("#406289"),Child=searchbox,Margin=new Thickness(0,0,7,6)});
        line.Children.Add(Small("Search",()=>{Apply();return Task.CompletedTask;}));
        if(input.Text.Length!=0) line.Children.Add(Small("Clear",()=>{searches[page]="";return Task.CompletedTask;}));
        if(page==1) {
            line.Children.Add(Small(list?"Grid":"List",()=>{list=!list;return Task.CompletedTask;}));
            line.Children.Add(Small(sortTitle?"A – Z":"Recent",()=>{sortTitle=!sortTitle;return Task.CompletedTask;}));
        }
        if(page==2 && filter==null) line.Children.Add(Small(allAttempts?"By mod":"All attempts",()=>{allAttempts=!allAttempts;return Task.CompletedTask;}));
        if(page==2) line.Children.Add(Small(new[]{"Any date","Today","Last 7 days"}[period],()=>{period=(period+1)%3;return Task.CompletedTask;}));
        if(page==3) return;
        var filters=Row();
        var labels=page==1?new[]{"All","Enabled","Disabled","Needs attention"}:new[]{"All","Running","Pending review","Ready","Stopped"};
        foreach(var index in Enumerable.Range(0,labels.Length)) {
            filters.Children.Add(Small(labels[index],()=>{if(page==1) installedFilter=index;else outcome=index;return Task.CompletedTask;},
                (page==1?installedFilter:outcome)==index));
        }
    }
    bool Match(params string[] words)=>string.IsNullOrWhiteSpace(searches[page]) ||
        words.Any(word=>word?.Contains(searches[page].Trim(),StringComparison.CurrentCultureIgnoreCase)==true);
    void Empty(string message) {
        var box=Tile(Body,Blue);
        box.Children.Add(Line(message,Brushes.White,17,true));
        if(page==3) box.Children.Add(Line("Restoring a mod brings back its history. You choose when to enable it."));
        else {
            var row=Controls(box);
            row.Children.Add(Small("Create",()=>{page=0;return Task.CompletedTask;},true));
            row.Children.Add(Small("Clear filters",()=>{searches[page]="";installedFilter=period=outcome=0;filter=null;return Task.CompletedTask;}));
        }
    }
    void TrashButton(WrapPanel row,Guid id,Guid family) {
        bool waiting=trashChoice==family;
        row.Children.Add(Small(waiting?"Confirm move":"Trash",async ()=>{
            if(trashChoice!=family) {
                trashChoice=family;
                notice="Moving to Trash disables this mod and groups all versions there. Restore it from Trash.";
                return;
            }
            trashChoice=null;
            await Commit(id,false,true);
        },false,!Lib.Updating(family)));
        if(waiting) row.Children.Add(Small("Keep",()=>{trashChoice=null;notice=null;return Task.CompletedTask;}));
    }
}

using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ModLab;

internal partial class Panel
{
    bool previewOptions;
    Guid? configuring;
    Task OpenSettings(Guid family) {
        configuring=family;
        inspecting=tracking=null;
        page=7;
        Scroll.ScrollToTop();
        return Task.CompletedTask;
    }

    void ModSettings() {
        if(previewOptions) {
            var example=new Manifest {title="Storm Lance",revision=2,settings=[
                "Tune|speed|Projectile speed|24|1|40|m/s","Tune|charge|Charge time|1.5|0.5|4|s",
                "Binding|burst|Release burst|G","Switch|spark|Afterglow|1",
                "Choice|mode|Focus|Arc|Arc|Beam","Tint|core|Core color|73E7FF"]};
            RenderOptions([(Guid.Empty,new Slot(Guid.Empty,true),example,Option.Parse(example.settings))]);
            return;
        }
        var items=Lib.Installed.Select(p=>(family:p.Key,slot:p.Value,data:CardData(p.Value.Id)))
            .Where(x=>x.data?.settings is {Length:>0}).OrderBy(x=>x.data.title)
            .Select(x=>(x.family,x.slot,x.data,options:Option.Parse(x.data.settings))).ToArray();
        if(items.Length==0) {
            var empty=Tile(Body,Blue);
            empty.Children.Add(Line("No configurable mods installed",Brushes.White,17,true));
            empty.Children.Add(Line("Settings appear here when a mod exposes controls. You can ask for adjustable values or a remappable action in an update.",Sub,14));
            Controls(empty).Children.Add(Small("Installed Mods",()=>{page=1;return Task.CompletedTask;},true));
            return;
        }
        RenderOptions(items);
    }

    void RenderOptions((Guid family,Slot slot,Manifest data,Option[] options)[] items) {
        var current=items.FirstOrDefault(x=>x.family==configuring);
        if(current.data==null) current=items[0];
        configuring=current.family;
        var picker=Controls(Tile(Body,Mint));
        foreach(var item in items)
            picker.Children.Add(Small(item.data.title,()=>OpenSettings(item.family),item.family==current.family));
        var card=Tile(Body,Mint);
        Header(card,current.data.title,current.data.revision,current.slot.Enabled?"Enabled":"Disabled",Mint);
        card.Children.Add(Line("Saved on this PC. Changes take effect when you resume play.",Sub,13));
        var culture=CultureInfo.InvariantCulture;
        foreach(var opt in current.options) {
            var value=Lib.Setting(current.family,opt);
            void SaveValue(string next) {
                if(!opt.Valid(next))return;
                string key=Library.SettingKey(current.family,opt);
                if(next==opt.Default)Lib.TuningValues.Remove(key);
                else Lib.TuningValues[key]=next;
                try {Lib.Save();}
                catch(Exception) {notice="Could not save mod settings to this PC.";UpdateStatus();}
            }
            var row=Controls(card);
            row.Margin=new Thickness(0,14,0,4);
            var label=Line(opt.Label,Brushes.White,15,true);
            label.Width=narrow?155:215;label.VerticalAlignment=VerticalAlignment.Center;
            row.Children.Add(label);
            if(opt.Kind=="Tune") {
                var slider=new Slider {Minimum=opt.Min,Maximum=opt.Max,Value=double.Parse(value,culture),
                    Width=narrow?130:220,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,4,12,0)};
                var reading=Line(value+" "+opt.Unit,Mint,14);
                slider.ValueChanged+=(_,_)=>{
                    reading.Text=((float)slider.Value).ToString("G6",culture)+" "+opt.Unit;
                    if(!slider.IsMouseCaptureWithin)SaveValue(((float)slider.Value).ToString("R",culture));
                };
                slider.LostMouseCapture+=(_,_)=>SaveValue(((float)slider.Value).ToString("R",culture));
                row.Children.Add(slider);row.Children.Add(reading);
            } else if(opt.Kind=="Switch") {
                row.Children.Add(Small(value=="1"?"On":"Off",()=>{
                    SaveValue(value=="1"?"0":"1");
                    return Task.CompletedTask;
                },value=="1"));
            } else if(opt.Kind=="Tint") {
                var swatch=new Border{Width=28,Height=28,CornerRadius=new CornerRadius(6),Background=ColorBrush("#"+value)};
                var hex=new TextBox{Text=value,Background=ColorBrush("#132535"),Foreground=Brushes.White,MaxLength=6,Width=102,Padding=new Thickness(7,4,7,4),Margin=new Thickness(8,0,0,0)};
                hex.TextChanged+=(_,_)=>{
                    hex.Foreground=opt.Valid(hex.Text)?Brushes.White:Amber;
                    if(!opt.Valid(hex.Text))return;
                    swatch.Background=ColorBrush("#"+hex.Text); SaveValue(hex.Text);
                };
                row.Children.Add(swatch);row.Children.Add(hex);row.Children.Add(Line("  RGB hex",Sub,13));
                var palette=new WrapPanel{Margin=new Thickness(8,2,0,0)};
                foreach(var rgb in new[]{"FFFFFF","73E7FF","81F9BC","F4CD69","FF806D","BB9CFF","202B40"}) {
                    var pick=new Button {Width=24,Height=24,Padding=new Thickness(1),Margin=new Thickness(2,0,0,0),ToolTip="#"+rgb,
                        Content=new Border{Width=16,Height=16,CornerRadius=new CornerRadius(8),Background=ColorBrush("#"+rgb)}};
                    System.Windows.Automation.AutomationProperties.SetName(pick,"Set "+opt.Label+" to "+rgb);
                    pick.Click+=(_,_)=>hex.Text=rgb;
                    palette.Children.Add(pick);
                }
                row.Children.Add(palette);
            } else {
                var box=new ComboBox{ItemsSource=opt.Kind=="Binding"?Option.Keys:opt.Choices,
                    SelectedItem=value,Width=175,MaxDropDownHeight=250};
                box.SelectionChanged+=(_,_)=>{
                    if(box.SelectedItem is string next && next!=value) {
                        value=next;SaveValue(next);
                        if(opt.Kind=="Binding")Dispatcher.BeginInvoke(new Action(()=>{if(page==7)Draw();}));
                    }
                };
                row.Children.Add(box);
                if(opt.Kind=="Binding") {
                    var used=items.Where(x=>x.slot.Enabled && (x.family==current.family ||
                        !(x.data.AddsScene && (current.data.BaseOnly || current.data.AddsScene) || current.data.AddsScene && x.data.BaseOnly)))
                        .SelectMany(x=>x.options.Where(o=>o.Kind=="Binding" && (x.family!=current.family || o.Id!=opt.Id) &&
                            Lib.Setting(x.family,o)==value).Select(o=>x.data.title+" / "+o.Label)).ToList();
                    if(value is "W" or "A" or "S" or "D" or "Space" or "LeftShift" or "MouseLeft" or "Tab" ||
                        value.StartsWith("Digit") && value!="Digit0")used.Add("base game");
                    if(used.Count!=0)card.Children.Add(Line(value+" is also bound to "+string.Join(", ",used),Amber,13));
                }
            }
        }
        Controls(card).Children.Add(Small("Reset to defaults",()=>{
            foreach(var opt in current.options)Lib.TuningValues.Remove(Library.SettingKey(current.family,opt));
            Lib.Save();return Task.CompletedTask;
        }));
    }
}

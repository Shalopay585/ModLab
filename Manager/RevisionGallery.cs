using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;

namespace ModLab;

internal partial class Panel
{
    BitmapImage SavedFrame(Guid id,Manifest meta,int i) {
        if(meta?.gallery==null || i>=meta.gallery.Length)return null;
        try {
            var path=Lib.Frame(id,i);
            if(new FileInfo(path) is not {Exists:true,Length:>32 and <=6291456})return null;
            var png=File.ReadAllBytes(path);
            if(Convert.ToHexString(SHA256.HashData(png))!=meta.gallery[i])return null;
            int w=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16,4));
            int h=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20,4));
            if(w<1 || h<1 || w>4096 || h>4096 || (long)w*h>4194304)return null;
            using var input=new MemoryStream(png);
            var frame=new BitmapImage();
            frame.BeginInit();frame.StreamSource=input;frame.CacheOption=BitmapCacheOption.OnLoad;
            frame.DecodePixelWidth=Math.Min(w,1000);
            frame.EndInit();frame.Freeze();
            return frame;
        } catch(Exception) {return null;}
    }

    void RevisionGallery(StackPanel parent,Guid id,Manifest data) {
        if(data.gallery is not {Length:>0})return;
        var expander=new Expander {Header="Screenshots and models",Foreground=Mint,Margin=new Thickness(0,8,0,8)};
        parent.Children.Add(expander);
        expander.Expanded+=(_,_)=>{
            if(expander.Content!=null)return;
            var body=new StackPanel();
            expander.Content=body;
            var choices=Controls(body);
            var views=new UniformGrid {Rows=1,Margin=new Thickness(0,6,0,10)};
            body.Children.Add(views);
            void Show(int index) {
                views.Children.Clear();
                void Frame(BitmapImage image,string caption) {
                    if(image==null)return;
                    var panel=new StackPanel{Margin=new Thickness(4)};
                    panel.Children.Add(Line(caption,Sub,13,true));
                    panel.Children.Add(new Image{Source=image,Stretch=Stretch.Uniform,MaxHeight=390});
                    views.Children.Add(panel);
                }
                var other=Lib.Installed.TryGetValue(Lib.Family(id),out var installed) && installed.Id!=id
                    ?installed.Id:Lib.History.FirstOrDefault(j=>j.Id==id)?.Parent;
                if(index<3 && other is Guid prior && CardData(prior) is Manifest before)
                    Frame(SavedFrame(prior,before,index),"v"+before.revision);
                Frame(SavedFrame(id,data,index),"v"+data.revision);
                if(views.Children.Count==0)views.Children.Add(Line("This image is unavailable offline.",Sub,13));
            }
            for(int i=0;i<data.gallery.Length;i++) {
                int n=i;
                var button=new Button {Content=n switch {0=>"Spawn",1=>"Action",2=>"Later",_=>"Model "+(n-2)},
                    Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,6,6,0)};
                button.Click+=(_,_)=>Show(n);
                choices.Children.Add(button);
            }
            Show(0);
        };
    }
}

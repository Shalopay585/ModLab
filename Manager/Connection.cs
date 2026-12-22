#if MODLAB_VERSIONED
using System;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ModLab;

internal partial class Panel
{
    readonly PrivateServer privateServer=new();
    readonly PasswordBox openBox=new(),anthropicBox=new();
    string privateNote;
    string[] privateAdapters;
    bool OnPrivate=>host.Private && privateServer.Ready && string.Equals(host.OwnerPath,
        Path.Combine(privateServer.Folder,"private","owner.key"),StringComparison.OrdinalIgnoreCase);
    void WireServer() {
        privateServer.Changed+=()=>{
            if(!privateServer.Active){openBox.Clear();anthropicBox.Clear();privateNote=null;nextPoll=0;}
            if(!closing && !playing && !busy && page==4)Draw();
        };
        privateServer.KeysChanged+=()=>{
            if(OnPrivate) _=host.Discover(true);
        };
        privateServer.InviteReady+=()=>{
            try {
                if(page!=4 || playing || closing)return;
                Clipboard.SetText(File.ReadAllText(Path.Combine(privateServer.Folder,"Data","private","Invite.txt")));
                privateNote="One-use invite copied. Send it privately within 15 minutes.";
            } catch(Exception){privateNote="Could not copy. Create a new invite.";}
            if(!busy)Draw();
        };
    }
    Task UsePrivate()=>SwitchProfile(Host.OpenPrivate(privateServer.Folder),true);
    Task StartPrivate() {
        privateNote=null;
        _=privateServer.Run(async ()=>{
            if(!closing && !busy && !playing && page==4)await Act(UsePrivate);
        });
        return Task.CompletedTask;
    }
    static string[] Adapters() {
        try {
            return NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up &&
                n.GetIPProperties().UnicastAddresses.Any(ip=>{
                    var b=ip.Address.GetAddressBytes();
                    return b.Length==4 && (b[0]==10 || b[0]==172 && b[1] is >=16 and <=31 ||
                        b[0]==192 && b[1]==168 || b[0]==26 && (n.Name.Contains("Radmin",StringComparison.OrdinalIgnoreCase) ||
                        n.Description.Contains("Radmin",StringComparison.OrdinalIgnoreCase)));
                })).Select(n=>n.Name).ToArray();
        } catch(NetworkInformationException){return [];}
    }
    void DrawPrivateServer() {
        var server=privateServer;
        var box=Tile(Body,Mint);
        box.Children.Add(Line("My private server",Brushes.White,18,true));
        box.Children.Add(Line(server.Status+(server.Ready?"   ·   "+(server.Shared?server.Address+"   /   "+server.Adapter:"This PC only"):""),
            server.Ready?Mint:server.Active?Blue:Sub,14,true));
        box.Children.Add(Line(server.Folder??$"Extract ModLab Server v{LocalProof.Release} and choose its folder.",Sub,13));
        var row=Controls(box);
        if(!server.Active) {
            row.Children.Add(Small(server.Folder==null?"Choose server folder":"Change folder",()=>{
                var dialog=new OpenFolderDialog{Title="Choose the extracted ModLab-Server folder",Multiselect=false};
                if(Directory.Exists(server.Folder))dialog.InitialDirectory=server.Folder;
                if(dialog.ShowDialog(this)==true) {
                    server.Select(dialog.FolderName);
                    privateNote=null;
                }
                return Task.CompletedTask;
            },server.Folder==null));
            privateAdapters??=Adapters();
            var access=new ContextMenu {Background=ColorBrush("#1D3043"),Foreground=Brushes.White,BorderBrush=ColorBrush("#47647E")};
            var adapter=Small((server.Adapter=="loopback-test"?"This PC only":Abbreviate(server.Adapter,25))+"   ▾",()=>{
                access.IsOpen=true;return Task.CompletedTask;
            });
            access.PlacementTarget=adapter;
            access.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
            foreach(string name in new[]{"loopback-test"}.Concat(privateAdapters)) {
                var choice=new MenuItem {Header=name=="loopback-test"?"This PC only":"Share on "+name.Replace("_","__"),
                    IsCheckable=true,IsChecked=name==server.Adapter,Foreground=server.Adapter==name?Mint:Brushes.White};
                choice.Click+=(_,_)=>{server.Adapter=name;Draw();};
                access.Items.Add(choice);
            }
            adapter.ToolTip="Choose a private network to allow invited devices.";
            row.Children.Add(adapter);
            row.Children.Add(Small("Start private server",StartPrivate,true,server.Folder!=null));
            box.Children.Add(Line(server.Adapter=="loopback-test"?
                "Your server uses a separate mod library. Closing ModLab lets accepted jobs finish before the server stops.":
                "Paired players on this network can use your provider quota. Invite only trusted players.",Sub,13));
        } else if(server.Ready) {
            if(!OnPrivate) row.Children.Add(Small("Connect to my server",UsePrivate,true));
            row.Children.Add(Small("Stop server",()=>{server.Stop();return Task.CompletedTask;}));
            if(server.Shared) {
                row.Children.Add(Small("Copy new invite",()=>{server.Send("invite");return Task.CompletedTask;}));
                row.Children.Add(Small("Refresh devices",()=>{server.Send("devices");return Task.CompletedTask;}));
                foreach(var device in server.Devices) {
                    var deviceRow=Controls(box);
                    deviceRow.Children.Add(Line("Paired device   "+device[..12]+"     "));
                    deviceRow.Children.Add(Small("Revoke",()=>{server.Send("revoke "+device);return Task.CompletedTask;}));
                }
            }
        }
        if(privateNote!=null)box.Children.Add(Line(privateNote,Amber,13));
        var ai=Tile(Body,Blue);
        ai.Children.Add(Line("AI on this PC",Brushes.White,16,true));
        var commands=Controls(ai);
        foreach(var name in new[]{"codex","claude"}) {
            var label=ProviderName(name);
            var found=PrivateServer.Find(name)!=null;
            int count=OnPrivate?host.Engines.Count(x=>x.Provider==name):0;
            string status=count>0?$"{count} models":!found?"Not found":!OnPrivate?"Installed":
                host.LoadingModels?"Checking…":"Check sign-in";
            var chip=Line(label+"   ·   "+status,count>0 || found?Mint:Sub,13,true);
            chip.ToolTip="Installed means the executable was found. The model list does not confirm sign-in or quota.";
            chip.Margin=new Thickness(0,5,20,4);
            commands.Children.Add(chip);
        }
        commands.Children.Add(Small("Refresh",()=>{
            privateAdapters=Adapters();
            if(!privateAdapters.Contains(server.Adapter) && !server.Active)server.Adapter="loopback-test";
            if(OnPrivate)server.Send("refresh");
            return Task.CompletedTask;
        },false,!OnPrivate || !host.LoadingModels));
        if(!server.Ready) {
            ai.Children.Add(Line("Start your server to manage OpenAI and Anthropic keys. A CLI login is optional.",Sub,13));
            return;
        }
        ai.Children.Add(Line("Keys are encrypted for this Windows account and server. Removing a saved key restores any system setting.",Sub,13));
        void KeyRow(string name,string label,string state,PasswordBox entry) {
            var controls=Controls(ai);
            var tag=Line(label+"   ·   "+(state switch {
                "saved"=>"Saved","locked"=>"Locked","environment"=>"From system",_=>"No key"
            }),state=="locked"?Amber:state=="empty"?Sub:Mint,13,true);
            tag.Width=162;tag.VerticalAlignment=VerticalAlignment.Center;
            controls.Children.Add(tag);
            if(entry.Parent is WrapPanel parent)parent.Children.Remove(entry);
            entry.Width=175;entry.MaxLength=1024;entry.Padding=new Thickness(8,5,8,5);
            entry.Background=ColorBrush("#132033");entry.Foreground=Brushes.White;entry.CaretBrush=Brushes.White;
            entry.BorderBrush=ColorBrush("#47647E");entry.Margin=new Thickness(0,0,6,4);
            entry.ToolTip="Paste the "+label+" key";
            System.Windows.Automation.AutomationProperties.SetName(entry,label+" key");
            controls.Children.Add(entry);
            controls.Children.Add(Small(state=="saved"?"Replace":"Save",()=>{
                var value=entry.Password.Trim();
                if(value.Length==0 || !value.All(c=>c>32 && c<127)) {
                    privateNote="Paste a single API key before saving.";return Task.CompletedTask;
                }
                entry.Clear();privateNote=null;
                server.Send("key "+name+" "+value);
                return Task.CompletedTask;
            },true));
            if(state is "saved" or "locked")
                controls.Children.Add(Small("Remove",()=>{
                    entry.Clear();privateNote=null;server.Send("key "+name+" ");return Task.CompletedTask;
                }));
            if(state=="locked")ai.Children.Add(Line("Windows could not unlock this key. Replace it for the current account or remove it.",Amber,12));
            if(OnPrivate && state is "saved" or "environment") {
                int available=host.Engines.Count(x=>x.Provider==name);
                ai.Children.Add(Line(host.LoadingModels?"Checking access…":available>0?$"{available} models available in Create":
                    "No models returned. Check the key, account access and network.",available>0?Sub:Amber,12));
            }
        }
        KeyRow("openai","OpenAI",server.OpenAI,openBox);
        KeyRow("anthropic","Anthropic",server.Anthropic,anthropicBox);
    }
}
#endif

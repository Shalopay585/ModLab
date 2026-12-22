using System;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using Button=UnityEngine.UI.Button;
using Text=UnityEngine.UI.Text;
using Image=UnityEngine.UI.Image;

namespace ModLab
{
    internal sealed class LabMenu
    {
        static Color Hex(string value) { ColorUtility.TryParseHtmlString("#"+value,out var c); return c; }
        static readonly Color Ink=Hex("131A21"), Tile=Hex("202B35"), Edge=Hex("34434F"),
            White=Hex("F4F7FA"), Muted=Hex("B9C9D2"), Accent=Hex("65E5BD"), Amber=Hex("FFD392");
        readonly Font font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        readonly string[] tabs={"Create","Installed Mods","History","Trash","Connection"};
        readonly Button[] nav=new Button[5];
        readonly RectTransform hud,shade,entry;
        readonly Text connection, info, heading, details, line, notice, progress, counter;
        readonly Button primary,secondary,profile;
        readonly Text badge;
        bool notify;
        float until;
        readonly InputField prompt;
        int page;
        readonly Action<string> command;
        public string Prompt => prompt.text;

        public LabMenu(Transform owner,Action<string> action)
        {
            command=action;
            var canvas=new GameObject("Protected UI",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler),typeof(GraphicRaycaster));
            canvas.transform.SetParent(owner,false);
            var screen=canvas.GetComponent<Canvas>();
            screen.renderMode=RenderMode.ScreenSpaceOverlay;
            screen.sortingOrder=32000;
            var scaler=canvas.GetComponent<CanvasScaler>();
            scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution=new Vector2(1440,900);
            scaler.matchWidthOrHeight=.5f;
            var events=new GameObject("Protected input",typeof(EventSystem),typeof(InputSystemUIInputModule));
            events.transform.SetParent(owner,false);
            events.GetComponent<EventSystem>().sendNavigationEvents=false;
            hud=Fill(canvas.transform,"HUD",Color.clear);
            var hint=Box(hud,"Shortcut",0,0,164,42,Ink);
            hint.anchorMin=hint.anchorMax=new Vector2(0,1);
            hint.pivot=new Vector2(0,1);
            hint.anchoredPosition=new Vector2(24,-24);
            Label(hint,"ESC    /    Mod AI",0,0,164,42,17,White,true,true);
            var reticle=Box(hud,"Reticle",0,0,6,6,White);
            reticle.GetComponent<Image>().raycastTarget=false;
            var bottom=Box(hud,"Controls",0,0,660,42,Ink);
            bottom.anchorMin=bottom.anchorMax=new Vector2(.5f,0);
            bottom.anchoredPosition=new Vector2(0,44);
            line=Label(bottom,"",0,0,650,40,16,White,true,true);
            notice=Label(hud,"",0,0,680,44,17,White,true,true);
            notice.rectTransform.anchorMin=notice.rectTransform.anchorMax=new Vector2(.5f,1);
            notice.rectTransform.anchoredPosition=new Vector2(0,-46);
            notice.gameObject.AddComponent<Shadow>().effectDistance=new Vector2(1,-2);

            shade=Fill(canvas.transform,"Manager",new Color(.01f,.03f,.06f,.74f));
            var panel=Box(shade,"Workspace",0,0,976,616,Ink);
            Box(panel,"Accent",-452,252,6,32,Accent);
            Label(panel,"Mod AI",-325,252,216,48,32,White,false,true);
            Label(panel,"MOD LAB    /    04.1",-121,251,190,30,15,Muted,false,true);
            connection=Label(panel,"",223,251,205,36,16,Accent,true,true);
            var close=MakeButton(panel,"Esc    Close",385,252,132,40,false);
            close.onClick.AddListener(()=>command("Close"));
            for (int i=0;i<tabs.Length;i++) {
                int selected=i;
                nav[i]=MakeButton(panel,tabs[i],-360+180*i,173,180,54,false);
                nav[i].onClick.AddListener(()=>Select(selected));
            }
            Box(panel,"Separator",0,145,900,2,Edge);
            heading=Label(panel,"",-100,96,700,48,28,White,false,true);
            badge=Label(panel,"PREBUILT FIXTURE",337,96,220,38,15,Amber,true,true);
            entry=Box(panel,"Prompt",0,5,900,104,Tile);
            prompt=entry.gameObject.AddComponent<InputField>();
            prompt.textComponent=Label(entry,"",0,0,860,78,19,White);
            prompt.textComponent.supportRichText=false;
            prompt.textComponent.verticalOverflow=VerticalWrapMode.Truncate;
            prompt.characterLimit=512;
            prompt.lineType=InputField.LineType.MultiLineNewline;
            prompt.targetGraphic=entry.GetComponent<Image>();
            prompt.customCaretColor=true;
            prompt.caretColor=Accent;
            prompt.text="Make the orange crates float toward me while I hold F.";
            prompt.onValueChanged.AddListener(_=>RefreshCount());
            details=Label(panel,"",0,-24,900,172,19,Muted);
            details.supportRichText=false;
            details.resizeTextForBestFit=true;
            details.resizeTextMinSize=12;
            details.resizeTextMaxSize=19;
            info=Label(panel,"",-65,-92,770,54,17,Muted);
            counter=Label(panel,"",397,-91,106,34,15,Muted,true);
            RefreshCount();
            progress=Label(panel,"",0,-150,900,56,18,Accent);
            progress.supportRichText=false;
            Box(panel,"Divider",0,-197,900,1,Edge);
            Label(panel,"GAME PAUSED", -335,-250,230,42,15,Muted,false,true);
            profile=MakeButton(panel,"",-126,-250,198,52,false);
            primary=MakeButton(panel,"",343,-250,214,52,true);
            secondary=MakeButton(panel,"",105,-250,214,52,false);
            heading.supportRichText=false;
            notice.supportRichText=false;
            Select(0);
        }

        public void SetProfile(bool author)
        {
            prompt.text=author?"Spawn a new physics cube in front of me whenever I press F.":"Give me a quick side step when I press Q.";
            badge.text=author?"CODEX    /    MODS":"PREBUILT FIXTURE";
        }
        void RefreshCount() => counter.text=prompt.text.Length+" / 512";
        public void Show(bool visible)
        {
            hud.gameObject.SetActive(!visible);
            shade.gameObject.SetActive(visible);
            if (!visible) prompt.DeactivateInputField();
        }

        public void Select(int index)
        {
            page=index;
            for(int i=0;i<nav.Length;i++) {
                nav[i].image.color=i==page?Tile:Ink;
                nav[i].GetComponentInChildren<Text>().color=i==page?Accent:Muted;
            }
        }

        public void Draw(bool online,bool remote,bool saved,bool launch,bool installed,bool enabled,bool trash,Job job,bool working,string status,string title,bool author,bool strafe,Manifest candidate,Manifest installedInfo,int objectCount,string objectNotice)
        {
            bool active=job!=null && !job.complete;
            line.text="WASD   Move       Shift   Sprint       Space   Jump       "+(strafe?"Q   Side step":"Mouse   Look");
            if (active) notify=true;
            else if (notify) {until=Time.unscaledTime+8;notify=false;}
            notice.text=active || working || Time.unscaledTime<until || job?.stage=="Ready" && !installed ? status : "";
            if (objectCount>=0 && !active && !string.IsNullOrEmpty(objectNotice)) notice.text=objectNotice;
            if (!shade.gameObject.activeSelf) return;
            connection.text=(remote?"VPN":"LOCAL")+(online?" ONLINE":" OFFLINE");
            connection.color=online?Accent:Amber;
            progress.text=status+(author && objectCount>=0?"     /     "+objectCount+" active objects":"");
            Bind(profile,author?"Side step":"Gameplay AI",!working && !active);
            bool review=candidate!=null && !installed && page==0;
            bool entryVisible=page==0 && !review;
            entry.gameObject.SetActive(entryVisible);
            counter.gameObject.SetActive(entryVisible);
            prompt.interactable=!working && !active;
            info.text="";
            details.text="";
            heading.text=tabs[page];
            string main=null,other=null;
            if (page==4) {
                heading.text=remote?"Private host":"Local server";
                details.text=(remote?"Using the saved private host. Use local to check this PC.":"Checking this PC automatically. To connect to a friend, join the same VPN and copy their one-time invitation.")+
                    "\n\nPaste invite pairs a new device profile. Your existing files remain on disk. A trusted host receives your prompts and generates mods on their PC.";
                main="Paste invite";
                other=remote?"Use local":saved?"Use saved":launch && !online?"Start local server":"Retry";
            } else if (review) {
                heading.text="Review   /   Side step     v1";
                details.text="Tap Q to dash to the right. This is the fixed test mod.\n\nUses          Q key input, player movement impulse\nReplaces    Nothing\nConflicts    None";
                if (author) {
                    heading.text="Review   /   "+candidate.title;
                    details.text=Describe(candidate);
                }
                main=online?"Apply":"Retry";
                other=online?"Dismiss":launch?"Start local server":null;
            } else if (page==0) {
                heading.text="Request a mod";
                info.text=author?(installed?"Move this mod to Trash before creating another.":"Combine movement, object creation and physics. Review all changes before applying."):"This fixed test always returns Side step. Switch to Gameplay AI to use Codex.";
                if (candidate==null && job?.stage=="Ready" && online && !installed) main="Retry";
                else if (active) main=!online && launch?"Start local server":"Cancel";
                else if (!online) { main=launch?"Start local server":"Connection"; other="Retry"; info.text="Open Connection to pair with a private host or switch profiles."; }
                else if (installed) main="View installed";
                else main="Submit";
            } else if (page==1) {
                if (installed) {
                    heading.text=title+"     /     v1";
                    details.text=(enabled?"Enabled":"Disabled")+"    ·    Tap Q to dash to the right.\n\nUses          Q key input, player movement impulse\nReplaces    Nothing";
                    if (author) details.text=(enabled?"Enabled":"Disabled")+"    ·    "+Describe(installedInfo);
                    main=enabled?"Disable":"Enable"; other="Move to trash";
                } else details.text="Nothing installed in this category. Open Create to request a mod.";
            } else if (page==2) {
                heading.text="Latest request";
                details.text=job==null?"No requests yet.":job.stage+"\n\n"+job.prompt;
                if (job?.activity!=null && job.activity.Length>0) {
                    heading.text="Development activity";
                    details.text=string.Join("\n",job.activity.Skip(Math.Max(0,job.activity.Length-9)));
                }
                if (candidate!=null) main="Review";
                if (job?.stage=="Dismissed" && !installed) main="Reopen review";
                if (active) main="Cancel";
                if (installed) main="View installed";
                if (trash && main==null) main="View trash";
            } else {
                details.text=trash?(author?"Gameplay mod":"Side step")+"    /    latest removal\n\n"+
                    (installed?"An installed mod already occupies this slot.":"Restore the downloaded copy. It will remain disabled until you enable it."):"Trash is empty.";
                if (trash && !installed && !active && candidate==null) main="Restore";
            }
            Bind(primary,main,!working);
            Bind(secondary,other,!working);
        }

        static string Describe(Manifest m)
        {
            if (m==null || m.entries==null || m.entries.Any(p=>p==null) || m.replaces==null || m.uses==null) return "Missing local manifest. Move this mod to Trash.";
            var uses=m.uses.Where(x=>x!=null && !x.EndsWith(".inputs")).Select(x=>x.StartsWith("input.")?x.Substring(6):x);
            string changes=string.Join(", ",m.entries.Select(p=>p.mode=="tick"?"World script":p.mode+" "+p.entry));
            return m.summary+"\n"+changes+
                (m.adds.Length>0?"\nAdds   "+string.Join(", ",m.adds.Distinct()):"")+
                "\nUses   "+string.Join(", ",uses.DefaultIfEmpty("No inputs"));
        }

        void Bind(Button button,string label,bool available)
        {
            if (button.gameObject.activeSelf!=(label!=null)) button.gameObject.SetActive(label!=null);
            if (label==null) return;
            button.interactable=available;
            if (button.name==label) return;
            button.name=label;
            button.GetComponentInChildren<Text>().text=label;
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(()=>{
                if (label=="Connection") Select(4);
                else if (label=="Review") Select(0);
                else if (label=="View installed") Select(1);
                else if (label=="View trash") Select(3);
                else command(label);
            });
        }

        static RectTransform Box(Transform parent,string name,float x,float y,float w,float h,Color color)
        {
            var go=new GameObject(name,typeof(RectTransform),typeof(Image));
            var r=(RectTransform)go.transform;
            r.SetParent(parent,false);
            r.sizeDelta=new Vector2(w,h);
            r.anchoredPosition=new Vector2(x,y);
            go.GetComponent<Image>().color=color;
            return r;
        }
        static RectTransform Fill(Transform parent,string name,Color c)
        {
            var r=Box(parent,name,0,0,0,0,c);
            r.anchorMin=Vector2.zero;
            r.anchorMax=Vector2.one;
            return r;
        }
        Text Label(Transform parent,string value,float x,float y,float w,float h,int size,Color c,bool center=false,bool bold=false)
        {
            var go=new GameObject("Label",typeof(RectTransform),typeof(Text));
            var t=go.GetComponent<Text>();
            t.rectTransform.SetParent(parent,false);
            t.rectTransform.sizeDelta=new Vector2(w,h);
            t.rectTransform.anchoredPosition=new Vector2(x,y);
            t.font=font;
            t.fontSize=size;
            t.color=c;
            t.text=value;
            t.alignment=center?TextAnchor.MiddleCenter:TextAnchor.MiddleLeft;
            t.fontStyle=bold?FontStyle.Bold:FontStyle.Normal;
            t.raycastTarget=false;
            return t;
        }
        Button MakeButton(Transform parent,string value,float x,float y,float w,float h,bool primary)
        {
            var r=Box(parent,value,x,y,w,h,primary?Accent:Edge);
            var b=r.gameObject.AddComponent<Button>();
            b.targetGraphic=r.GetComponent<Image>();
            var colors=b.colors;
            colors.highlightedColor=new Color(.87f,.94f,1);
            colors.pressedColor=new Color(.7f,.8f,.9f);
            b.colors=colors;
            Label(r,value,0,0,w-6,h,17,primary?Ink:White,true,true);
            return b;
        }
    }
}

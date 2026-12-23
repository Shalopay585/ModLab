using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ModLab;

internal partial class Panel
{
    Brush Amber=>ColorBrush("#F4BE79");
    Brush Blue=>ColorBrush("#A6CFFB");

    Manifest CardData(Guid id,bool trashed=false)
    {
        try {return Lib.Details(id,trashed);}
        catch {return null;}
    }

    TextBlock Line(string value,Brush color=null,double size=14,bool bold=false)
    {
        return new TextBlock {
            Text=value,Foreground=color??Sub,FontSize=size,TextWrapping=TextWrapping.Wrap,
            FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Margin=new Thickness(0,2,0,2)
        };
    }

    static string TimeStamp(Job job)=>job.Started.ToLocalTime().ToString("dd MMM   HH:mm");
    static string SettingsSummary(Job job)=>(job.Model==null?"":job.Provider+" / "+job.Model+"    ·    ")+job.Effort+" effort limit   ·   "+(job.Fast?"Fast":"Standard")+"   ·   "+
        (job.Ambition!=null?job.Ambition+" ambition":job.Minutes is int minutes?minutes+" min (legacy)":"legacy settings");

    void Header(StackPanel panel,string title,int revision,string status,Brush color,Job active=null)
    {
        var head=new DockPanel {LastChildFill=true,Margin=new Thickness(0,0,0,2)};
        var badge=Line(status,color,12,true);
        badge.Margin=new Thickness(9,3,0,0);
        DockPanel.SetDock(badge,Dock.Right);
        head.Children.Add(badge);
        if(active!=null) timers[active.Id]=badge;
        var label=Line(title,Brushes.White,16,true);
        if(revision>0) label.Inlines.Add(new System.Windows.Documents.Run("    v"+revision){Foreground=Sub,FontSize=13});
        head.Children.Add(label);
        panel.Children.Add(head);
    }

    void Summary(StackPanel panel,Manifest meta,bool updateNote)
    {
        panel.Children.Add(Line(meta.summary,ColorBrush("#D6E1EE")));
        if(updateNote && meta.revision>1 && !string.IsNullOrWhiteSpace(meta.changes))
            panel.Children.Add(Line("What’s new   "+Abbreviate(meta.changes,98),Mint));
    }

    void Details(StackPanel panel,Guid id,Manifest meta,Job job,bool activityOnly=false)
    {
        var options=new System.Collections.Generic.List<string>();
        if(meta!=null) {
            options.Add("Play");
            if(!string.IsNullOrWhiteSpace(meta.changes)) options.Add("Changes");
            options.Add("How it works");
            options.Add("Targets");
        }
        if(job!=null) {
            options.Add(job.Kind=="shared"?"Origin":"Request");
            if(job.Activity?.Length>0) options.Add("Log");
        }
        if(options.Count==0) return;
        bool main=inspecting==id;
        var row=Controls(panel);
        var info=new StackPanel {Margin=new Thickness(0,6,0,6)};
        panel.Children.Add(info);
        void Note(string name,string text) {
            if(string.IsNullOrWhiteSpace(text)) return;
            var label=Line(name,Mint,12,true);
            label.Margin=new Thickness(0,6,0,3);info.Children.Add(label);
            info.Children.Add(Line(text,ColorBrush("#D2DFEA"),14));
        }
        void Show(string current) {
            row.Children.Clear();info.Children.Clear();
            foreach(string opt in options) {
                var button=new Button{Content=opt,Padding=new Thickness(9,5,9,5),FontSize=13,Margin=new Thickness(0,2,5,3),
                    Background=opt==current?Fade("#285169","#20435D"):ColorBrush("#292F4456"),
                    Foreground=opt==current?Brushes.White:Sub};
                button.Click+=(_,_)=>{
                    string selected=(!main && opt==current)?"":opt;
                    if(main) detail=selected; else tabs[id]=selected;
                    Show(selected);
                    Reveal(info);
                };
                row.Children.Add(button);
            }
            info.Visibility=string.IsNullOrEmpty(current)?Visibility.Collapsed:Visibility.Visible;
            switch(current) {
                case "Play":
                    Note("In game",meta.summary);
                    if(meta.AddsScene) Note("Start playing",IsInstalled(id)?"When enabled, open Scenes and choose Enter.":"After Apply, open Scenes and choose Enter.");
                    if(meta.ReplacesScene) Note("World","Replaces the outdoor playground while enabled.");
                    Note("Highlights",string.Join("   ·   ",(meta.adds??[]).Take(5)));
                    break;
                case "Changes":Note("Revision "+meta.revision,meta.changes);break;
                case "How it works":
                    var text=string.IsNullOrWhiteSpace(meta.implementation)?job?.LegacyNotes:meta.implementation;
                    Note("Inside the mod",string.IsNullOrWhiteSpace(text)?"This revision has no implementation notes.":text);
                    if(meta.views?.Length>0) Note("Camera passes",string.Join(" → ",meta.views.Select(v=>v.stage)));
                    if(meta.modelIds?.Length>0) Note("3D models",string.Join("   ·   ",meta.modelIds));
                    if(meta.animated?.Length>0) Note("GPU materials",meta.animated.Length.ToString());
                    break;
                case "Targets":
                    string List(string[] items)=>items==null?"Not recorded":items.Length==0?"None":string.Join("\n",items.Select(x=>"•   "+x));
                    Note("Adds",List(meta.adds));
                    Note("Replaces",List(meta.replaces));
                    Note("Uses",List(meta.uses));
                    if(meta.entries?.Length>0) Note("Methods",string.Join("\n",meta.entries.Select(e=>e.entry+"    "+e.mode+"   "+e.signature)));
                    break;
                case "Request":
                    if(job.Resume is Guid source && Lib.History.FirstOrDefault(j=>j.Id==source) is Job prior)
                        Note("Saved draft   ·   "+TimeStamp(prior),prior.Prompt);
                    Note(job.FollowUp?"Follow-up":job.RetryOf!=null?"Edited request":"Original request",job.Prompt);
                    Note("Settings",TimeStamp(job)+"   ·   "+SettingsSummary(job));break;
                case "Origin":Note("Signed import",TimeStamp(job)+"   ·   Updates are available to the original creator.");break;
                case "Log":
                    foreach(string item in job.Activity.Reverse()) info.Children.Add(Line(item,Sub,13));
                    break;
            }
        }
        Show(main?(options.Contains(detail)?detail:"Play"):tabs.TryGetValue(id,out var pick)&&options.Contains(pick)?pick:"");
    }

    WrapPanel Controls(StackPanel panel)
    {
        var row=new WrapPanel {Margin=new Thickness(0,6,0,0)};
        panel.Children.Add(row);
        return row;
    }

    void BeginEdit(PromptEdit target)
    {
        edit=target;
        prompt.Text=target.Text;
        prompt.CaretIndex=prompt.Text.Length;
        tracking=inspecting=null;filter=null;page=0;notice=null;
        Scroll.ScrollToTop();
        Dispatcher.BeginInvoke(new System.Action(()=>{prompt.Focus();prompt.ScrollToEnd();}));
    }

    void RetryActions(WrapPanel row,Job job)
    {
        if(job.Kind!="gameplay") return;
        var options=Lib.Retries(job).ToArray();
        if(job.CanResume && options.Any(o=>o.Resume==job.Id) && !job.FollowUp) {
            row.Children.Add(Small("Start over",()=>{
                BeginEdit(new PromptEdit(job,job.Parent,Text:job.Prompt));
                return Task.CompletedTask;
            },false,!Lib.Updating(job.Family())));
        }
        if(options.Length==0) row.Children.Add(Line("Draft unavailable. Refresh History or restore the mod.",Sub,13));
        foreach(var option in options) {
            string label=option.EditingFollowUp?"Edit & retry follow-up":option.EditingPrompt?"Edit prompt":option.Resume!=null?"Continue draft":
                option.Parent!=job.Parent?(job.FollowUp?"Edit as update":"Update mod"):
                job.Parent!=null?"Edit & retry update":"Edit & retry prompt";
            row.Children.Add(Small(label,()=>{BeginEdit(option);return Task.CompletedTask;},
                option==options[0],!Lib.Updating(job.Family()) && option!=edit));
        }
    }

    void UpdateButton(WrapPanel row,Job job)
    {
        if(job?.Kind!="gameplay") return;
        row.Children.Add(Small("Request update",()=>{BeginEdit(new PromptEdit(job,job.Id));return Task.CompletedTask;},false,!Lib.Updating(job.Family())));
    }

    int reviewTicket;
    Guid? verifying;
    string reviewError;
    async Task ReadReview(Library library,Guid id,int ticket)
    {
        try {
            var (package,meta)=await Task.Run(()=>{
                var copy=library.Load(id,false);
                return (copy,copy.Verify());
            });
            if(ticket!=reviewTicket || library!=Lib || inspecting!=id || closing) return;
            reviewedCopy=package;reviewedMeta=meta;
        } catch(Exception ex) {
            if(ticket!=reviewTicket || library!=Lib || inspecting!=id || closing) return;
            reviewError=ex.Message;
        }
        verifying=null;
        if(!busy && !playing) Draw();
    }

    Task Inspect(Job job)
    {
        if(!Lib.Cached(job.Id)) {
            host.BeginDownload(job);
            notice="Downloading in the background. You can keep playing.";
            return Task.CompletedTask;
        }
        if(verifying==job.Id) return Task.CompletedTask;
        reviewedCopy=null;reviewedMeta=null;reviewError=null;
        if(tracking==null && inspecting==null) Remember();
        tracking=null;
        detail="Play";
        inspecting=job.Id;notice=null;
        Scroll.ScrollToTop();
        verifying=job.Id;
        _=ReadReview(Lib,job.Id,++reviewTicket);
        return Task.CompletedTask;
    }

    void ExportButton(WrapPanel row,Guid id,Manifest meta)
    {
#if MODLAB_DIRECT
        if(meta?.Direct==true) row.Children.Add(Small("Export",()=>Export(id,meta)));
#endif
    }

#if MODLAB_DIRECT
    const string FileFilter="Signed Mod AI package (*.package)|*.package";
    Task Export(Guid id,Manifest meta)
    {
        string safe=new string(meta.title.Where(c=>!Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim(' ','.');
        var dialog=new SaveFileDialog {
            Title="Export mod",FileName=safe+" v"+meta.revision+".package",Filter=FileFilter,
            AddExtension=true,DefaultExt=".package",OverwritePrompt=false
        };
        try {
            if(dialog.ShowDialog(this)==true) {
                Lib.Export(id,dialog.FileName);
                notice="Exported "+Path.GetFileName(dialog.FileName);
            }
        } catch(Exception e) {notice="Export failed. "+e.Message;}
        return Task.CompletedTask;
    }

    Task Import()
    {
        var dialog=new OpenFileDialog{Title="Import a signed mod",Filter=FileFilter,CheckFileExists=true};
        try {
            if(dialog.ShowDialog(this)==true) {
                Remember();tracking=null;detail="Play";
                inspecting=Lib.Import(dialog.FileName);
                page=0;Scroll.ScrollToTop();
                notice="Signature verified. Review before applying.";
            }
        } catch(Exception e) {
            notice=e is InvalidDataException?"Import failed. "+e.Message:
                "Could not read this package. Choose a signed file exported from a compatible build.";
        }
        return Task.CompletedTask;
    }
#endif

    bool IsInstalled(Guid id)=>Lib.Installed.TryGetValue(Lib.Family(id),out var installed) && installed.Id==id;

    void TimelineButton(WrapPanel row,Job job) {
        if(job?.Timeline?.Length>0) row.Children.Add(Small("Timeline",()=>Track(job)));
    }

    int generationTab;
    void DrawRequests()
    {
        var running=Lib.ActiveJobs().OrderBy(j=>j.Started).ToArray();
        var ready=Lib.History.Where(j=>j.Complete && j.Stage=="Ready" && Lib.Pending.Contains(j.Id) && !Lib.Trash.Contains(j.Family())).ToArray();
        var failed=Lib.History.Where(j=>j.Complete && j.Stage!="Ready" && outcomes.Contains(j.Id) && !Lib.Trash.Contains(j.Family())).ToArray();
        var groups=new[]{running,ready,failed};
        string[] labels={"Running","For review","Stopped"};
        var tabs=Controls(Body);
        for(int i=0;i<groups.Length;i++) {
            int index=i;
            tabs.Children.Add(Small(labels[i]+"    "+groups[i].Length,()=>{generationTab=index;Scroll.ScrollToTop();return Task.CompletedTask;},generationTab==i));
        }
        Body.Children.Add(Line(generationTab switch {
            0=>"Follow live work or cancel a request. Completed revisions move to For review.",
            1=>"Review a finished revision before applying it. Dismissed revisions stay in History.",
            _=>"Inspect the final timeline or continue a saved draft. Earlier attempts are in History."
        },Sub,14));
        if(groups[generationTab].Length==0)
            Body.Children.Add(Line(generationTab==0?"No active generations.":generationTab==1?"No revisions waiting for review.":"No new stopped requests.",Mint,15,true));
        Action("Open History",()=>{page=2;filter=null;outcome=period=0;Scroll.ScrollToTop();return Task.CompletedTask;});
        foreach(var job in groups[generationTab]) {
            bool stopped=generationTab==2;
            var tint=stopped?Amber:job.Complete?Mint:Blue;
            var meta=job.Complete && !stopped?CardData(job.Id):null;
            var panel=meta==null?Tile(Body,tint):ListTile(Body,tint,job.Family(),meta.title,revision:job);
            if(meta!=null) {
                Header(panel,meta.title,meta.revision,"Awaiting review",tint);
                Summary(panel,meta,true);
            } else JobState(panel,job,tint);
            TransferBar(panel,job);
            if(!job.Complete) Chart(panel,job,true);
            else if(stopped) Details(panel,job.Id,null,job,true);
            var buttons=Controls(panel);
            if(!job.Complete) {
                buttons.Children.Add(Small("Live activity",()=>Track(job),true));
                buttons.Children.Add(Small("Cancel",()=>host.Cancel(job.Id),false,host.Online && job.Stage!="Cancelling"));
                continue;
            }
            TimelineButton(buttons,job);
            if(!stopped) buttons.Children.Add(Small(host.Transferring(job.Id)?"Downloading":host.Progress(job.Id)?.Failed==true?"Retry":Lib.Cached(job.Id)?"Review":"Download",()=>Inspect(job),true,!host.Transferring(job.Id)&&(Lib.Cached(job.Id)||host.Online)));
            else RetryActions(buttons,job);
            buttons.Children.Add(Small("Dismiss",()=>{outcomes.Remove(job.Id);Lib.Dismiss(job.Id);return Task.CompletedTask;}));
        }
    }

    void JobState(StackPanel panel,Job job,Brush color)
    {
        var source=job.Parent is Guid id?CardData(id):null;
        string kind=source?.title??(job.Parent!=null?"Update":job.Complete && job.Stage!="Ready"?"Original request":"New mod");
        if(job.Resume!=null) kind=(job.FollowUp?"Follow-up":"Continuation")+(source!=null?"   ·   "+source.title:"");
        else if(job.RetryOf!=null) kind="Retry   ·   "+kind;
        string label=!job.Complete?Elapsed(job):job.Stage=="Ready"?(Lib.Pending.Contains(job.Id)?"Awaiting review":"Ready"):TimeStamp(job);
        Header(panel,kind,job.Parent!=null?job.Revision:0,label,color,!job.Complete?job:null);
        if(!job.Complete) {
            panel.Children.Add(Line(Abbreviate(job.Prompt,76)));
            panel.Children.Add(Line(host.Online?job.Stage:"Reconnecting…",Blue,13,true));
            if(job.Activity?.LastOrDefault() is string last && !last.EndsWith(job.Stage,StringComparison.Ordinal))
                panel.Children.Add(Line(last,Sub,13));
        } else {
            panel.Children.Add(Line(Abbreviate(job.Prompt,120)));
            panel.Children.Add(Line(job.Stage=="Ready"?"Download to review":job.Stage,color,13));
            if(job.Stage!="Ready" && job.Kind=="gameplay") {
                foreach(var detail in (job.Activity??[]).Where(a=>a.StartsWith("Stopped during ") || a.StartsWith("Saved work · ")))
                    panel.Children.Add(Line(detail,Sub,13));
                if(Lib.FinishedCreate(job) is Job ready)
                    panel.Children.Add(Line((CardData(ready.Id)?.title??"This mod")+" v"+ready.Revision+" is ready. Further edits use that version.",Mint,13));
                else if(job.CanResume)
                    panel.Children.Add(Line(job.FollowUp?
                        "Continue the latest draft or edit the follow-up on the earlier draft.":
                        "Draft saved. You can continue with optional changes.",Mint,13));
                else if(Lib.Draft(job.Resume,job.Parent) is Job draft)
                    panel.Children.Add(Line("Your draft from "+TimeStamp(draft)+" is unchanged.",Mint,13));
                else if(job.Resume==null)
                    panel.Children.Add(Line(job.Parent==null?"No draft was saved. Edit the original prompt.":"No draft was saved. Retry from the same version.",Sub,13));
            }
        }
    }

    void Installed()
    {
#if MODLAB_DIRECT
        Action("Import mod",Import);
#endif
        Search("Search titles or gameplay effects");
        int seen=0;
        var gallery=new WrapPanel();
        bool rows=list;
        if(!rows) Body.Children.Add(gallery);
        var entries=Lib.Installed.OrderByDescending(x=>Lib.History.FirstOrDefault(j=>j.Id==x.Value.Id)?.Started).AsEnumerable();
        if(sortTitle) entries=entries.OrderBy(x=>CardData(x.Value.Id)?.title);
        foreach(var pair in entries) {
            var id=pair.Value.Id;
            bool active=pair.Value.Enabled;
            var job=Lib.History.FirstOrDefault(j=>j.Id==id);
            var meta=CardData(id);
            if(!Match(meta?.title,meta?.summary,job?.Prompt)) continue;
            string issue=null;
            if(meta==null) issue="Check compatibility or restore the package from History.";
            else if(!active) {
                try {issue=Lib.Conflict(id,meta);}
                catch {issue="An enabled package is missing or incompatible.";}
            }
            var candidate=Lib.History.FirstOrDefault(j=>j.Family()==pair.Key && Lib.Pending.Contains(j.Id) && j.Id!=id);
            if(installedFilter==1 && !active || installedFilter==2 && active || installedFilter==3 && issue==null && candidate==null) continue;
            seen++;
            var tint=active?Mint:issue!=null?Amber:Sub;
            var column=new StackPanel();
            if(!rows) {
                column.Width=Math.Floor((Studio.Width-Rail.Width.Value-73)/Columns);
                column.Margin=new Thickness(0,0,9,2);
                column.Width-=9;
                gallery.Children.Add(column);
            }
            section=rows?ListTile(Body,tint,pair.Key,meta?.title,revision:job):Tile(column,tint);
            if(!rows) Art(section,pair.Key,meta?.title,Math.Clamp((column.Width-26)/1.5,112,208),revision:job);
            string status=active?(Lib.Scene==pair.Key?"Current scene":"Enabled"):"Disabled";
            Header(section,meta?.title??"Unavailable mod",meta?.revision??job?.Revision??0,status,tint);
            if(meta!=null) {
                var blurb=Line(meta.summary,Sub,14);
                blurb.MaxHeight=43;blurb.MinHeight=rows?0:43;blurb.TextTrimming=TextTrimming.CharacterEllipsis;
                section.Children.Add(blurb);
            }
            if(issue!=null) section.Children.Add(Line(issue,Amber,13));
            var row=Controls(section);
            if(candidate!=null) row.Children.Add(Small((Lib.Cached(candidate.Id)?"Review v":"Download v")+candidate.Revision,()=>Inspect(candidate),true,Lib.Cached(candidate.Id)||host.Online));
            row.Children.Add(Small(active?"Disable":"Enable",()=>Commit(id,!active),!active,active || (player!=null && issue==null)));
            if(meta?.AddsScene==true && active && Lib.Scene!=pair.Key)
                row.Children.Add(Small("Enter",()=>Enter(pair.Key),true,player!=null));
            if(meta?.settings is {Length:>0}) row.Children.Add(Small("Configure",()=>OpenSettings(pair.Key)));
            if(meta!=null && job!=null) row.Children.Add(Small("Inspect",()=>Inspect(job)));
            TimelineButton(row,job);
            UpdateButton(row,job);
            var more=new Expander{Header="Manage versions",Foreground=Sub,Margin=new Thickness(0,5,0,0)};
            section.Children.Add(more);
            row=new WrapPanel {Margin=new Thickness(0,6,0,0)};more.Content=row;
            row.Children.Add(Small("Versions",()=>{filter=pair.Key;inspecting=null;page=2;Scroll.ScrollToTop();return Task.CompletedTask;}));
            ExportButton(row,id,meta);
            TrashButton(row,id,pair.Key);
            if(trashChoice==pair.Key) more.IsExpanded=true;
        }
        if(seen==0) Empty(Lib.Installed.Count==0?"Your library is empty":"No mods match these filters");
    }
    Guid? filter;
    void History(bool trash)
    {
        if(filter!=null && !trash) {
            Heading.Text="Versions";
            Action("All requests",()=>{filter=null;return Task.CompletedTask;});
        }
        if(!trash && host.Online) Action("Refresh",host.History);
        Search(trash?"Search removed mods":"Search names, changes or your request");
        if(trash) Body.Children.Add(Line("Restore all versions together. Nothing is enabled automatically.",Sub,13));
        var shown=new System.Collections.Generic.HashSet<Guid>();
        int seen=0;
        DateTime day=DateTime.MinValue;
        foreach(var job in Lib.History.OrderByDescending(j=>j.Started)) {
            bool deleted=Lib.Trash.Contains(job.Family());
            if(trash!=deleted || (!trash && filter!=null && job.Family()!=filter)) continue;
            if(job.Kind=="example" && !Lib.Installed.ContainsKey(job.Family())) continue;
            if(trash && job.Stage!="Ready") continue;
            if(!trash && (outcome==1 && job.Complete || outcome==2 && !Lib.Pending.Contains(job.Id) ||
                outcome==3 && job.Stage!="Ready" || outcome==4 && (!job.Complete || job.Stage=="Ready") ||
                period==1 && job.Started.LocalDateTime.Date!=DateTime.Today || period==2 && job.Started<DateTimeOffset.Now.AddDays(-7))) continue;
            bool ready=job.Stage=="Ready";
            var meta=ready?CardData(job.Id,trash):null;
            if(!Match(meta?.title,meta?.changes,meta?.summary,job.Prompt)) continue;
            bool grouped=trash || !allAttempts && filter==null;
            if(grouped && !shown.Add(job.Family())) continue;
            if(!grouped && job.Started.LocalDateTime.Date!=day) {
                day=job.Started.LocalDateTime.Date;
                Body.Children.Add(Line(day==DateTime.Today?"Today":day.ToString("dddd, d MMMM"),Mint,14,true));
            }
            seen++;
            var tint=trash?Sub:!job.Complete?Blue:ready?Mint:Amber;
            section=ListTile(Body,tint,job.Family(),meta?.title??job.Prompt,trash,job.Stage=="Ready"?job:null);
            if(meta!=null) {
                Header(section,meta.title,meta.revision,trash?"In Trash":Lib.Pending.Contains(job.Id)?"Review pending":TimeStamp(job),tint);
                Summary(section,meta,Lib.Pending.Contains(job.Id));
                if(!string.IsNullOrWhiteSpace(searches[page]) && job.Prompt?.Contains(searches[page],StringComparison.OrdinalIgnoreCase)==true)
                    section.Children.Add(Line(Abbreviate(job.Prompt,100),Blue,12));
            } else JobState(section,job,tint);
            TransferBar(section,job);
            if(job.Complete && inspecting!=job.Id && (!grouped || trash || !ready || meta==null)) Details(section,job.Id,meta,job,meta==null);
            var row=Controls(section);
            var count=Lib.History.Count(x=>x.Family()==job.Family());
            if(!trash && grouped && count>1)
                row.Children.Add(Small(count+" attempts",()=>{inspecting=null;filter=job.Family();outcome=period=0;searches[2]="";Scroll.ScrollToTop();return Task.CompletedTask;}));
            if(!job.Complete) {
                row.Children.Add(Small("Live activity",()=>Track(job),true));
                row.Children.Add(Small("Cancel",()=>host.Cancel(job.Id),false,host.Online && job.Stage!="Cancelling"));
                continue;
            }
            if(!trash) TimelineButton(row,job);
            if(!ready){RetryActions(row,job);continue;}
            if(trash) {
                row.Children.Add(Small("Restore history ("+count+")",()=>{
                    Remember();
                    Lib.SetTrash(job.Id,false);
                    inspecting=Lib.Cached(job.Id)?job.Id:null;
                    Lib.Save();page=inspecting!=null?0:2;filter=null;notice="Restored all revisions.";nextPoll=0;
                    return Task.CompletedTask;
                },true,!Lib.Updating(job.Family())));
                continue;
            }
            bool rollback=Lib.Installed.TryGetValue(job.Family(),out var slot) && slot.Id!=job.Id;
            row.Children.Add(Small(host.Transferring(job.Id)?"Downloading":host.Progress(job.Id)?.Failed==true?"Retry download":!Lib.Cached(job.Id)?"Download":IsInstalled(job.Id)?"Inspect":rollback?"Review version":"Review",()=>Inspect(job),true,!host.Transferring(job.Id)&&(host.Online || Lib.Cached(job.Id))));
            if(!Lib.Pending.Contains(job.Id)) UpdateButton(row,job);
            ExportButton(row,job.Id,meta);
            if(slot==null) TrashButton(row,job.Id,job.Family());
        }
        if(seen==0) Empty(trash?"Nothing here":"No requests in this view");
    }
}

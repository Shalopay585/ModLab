using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace ModLab;

internal record Engine(string Provider,string Model,string[] Efforts,bool Fast,bool Estimated);
internal record AgentSpan(int Id,string Role,string Subject,string Task,long Start,long? End=null,string Result=null);
internal record Job(Guid Id,string Prompt,DateTimeOffset Started,string Stage,bool Complete,string Kind,string[] Activity=null,Guid? Parent=null,Guid? Series=null,int Revision=1,bool Trashed=false,string Effort="low",bool Fast=false,[property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? Minutes=null,bool CanResume=false,string LegacyNotes=null,Guid? Resume=null,bool FollowUp=false,Guid? RetryOf=null,bool LocalOnly=false,string Ambition=null,AgentSpan[] Timeline=null,string Provider=null,string Model=null,bool Research=true)
{
    public Guid Family()=>Series??Id;
    public string Status => Complete ? Stage : Stage+"   ·   "+Math.Max(0,(int)(DateTimeOffset.UtcNow-Started).TotalSeconds)+" s";
}

// The history card being edited may differ from the checkpoint being restored.
// Keep the signed parent, draft and unsent text together through redraws and reconnects.
internal record PromptEdit(Job From,Guid? Parent,Guid? Resume=null,Guid? RetryOf=null,string Text="")
{
    public bool EditingPrompt=>Resume==From.Id && Text.Length!=0;
    public bool EditingFollowUp=>Resume!=null && Resume!=From.Id && Text.Length!=0;
    // Only send a new refinement when the player actually changed the original.
    public string Submission(string value)=>EditingPrompt && value.Trim()==Text.Trim()?"":value.Trim();
}
internal record Package(Guid Id,string Json,byte[] Program,string Proof=null)
{
    [System.Text.Json.Serialization.JsonIgnore] internal byte[] Signer {get;init;}
    public static readonly string Version=ReadVersion();
    static string ReadVersion()
    {
        using var reader=new StreamReader(typeof(Package).Assembly.GetManifestResourceStream("Version"));
        return reader.ReadToEnd().Trim();
    }
    public Manifest Metadata()=>JsonSerializer.Deserialize<Manifest>(Json,Library.Format)??throw new InvalidDataException("Missing mod manifest.");
    public Manifest Verify()
    {
        if(Id==Guid.Empty || Json==null || Program==null || Encoding.UTF8.GetByteCount(Json)>Wire.MaxManifest || Program.Length>Wire.MaxProgram)
            throw new InvalidDataException("Oversized package.");
        var data=Metadata();
        if(!data.CompatibleWith(Version)) throw new InvalidDataException("Made for another game version. Request an update.");
#if MODLAB_DIRECT
        if(data.Direct && !LocalProof.Verify(Proof,Json,Program,Signer))
            throw new InvalidDataException("Invalid publisher signature for this C# package.");
#endif
        data.ValidateCode(Id.ToString());
        data.VerifyCode(Program);
        return data;
    }
#if !MODLAB_NOVA
    public static Package Traversal()
    {
        var design=new Design {traversal=true};
        var bytes=Encoding.ASCII.GetBytes(Design.Encode("",JsonSerializer.Serialize(design,Library.Format)));
        var key=Guid.NewGuid();
        string id="logic."+key.ToString("N");
        var empty=new ModSet();
        var manifest=new Manifest {
            id=id,game=Version,api=5,revision=1,platform="win-x64",address=id+"/v1/gameplay",
            title="Wall ride",summary="Sprint and jump beside the wall to glide along it with camera roll. Bundled C# example.",
            entries=Array.Empty<PatchInfo>(),uses=design.Uses(empty),replaces=design.Replaces(empty),adds=design.Adds(empty),
            logicBytes=bytes.Length,logicHash=Convert.ToHexString(SHA256.HashData(bytes))
        };
        return new Package(key,JsonSerializer.Serialize(manifest,Library.Format),bytes);
    }
    public static Package Example()
    {
        using var reader=new StreamReader(typeof(Package).Assembly.GetManifestResourceStream("WideView"));
        string text="replace\n"+reader.ReadToEnd().Trim();
        var bytes=Encoding.ASCII.GetBytes(text);
        var part=new ModSet(text).Parts.Single();
        var key=Guid.NewGuid();
        string id="logic."+key.ToString("N");
        var entry=new PatchInfo {entry=part.Target,signature=part.Signature,mode="replace",args=part.Arguments,fields=part.BaseFields};
        var manifest=new Manifest {
            id=id,game=Version,api=5,revision=1,platform="win-x64",address=id+"/v1/gameplay",
            title="Wide view",summary="Widen the camera to 98 degrees and 105 while sprinting. Offline test.",
            entries=new[]{entry},uses=part.Dependencies(Router.Validate(entry.entry,entry.signature,entry.args,entry.fields)),
            replaces=new[]{entry.entry},adds=Array.Empty<string>(),
            logicBytes=bytes.Length,logicHash=Convert.ToHexString(SHA256.HashData(bytes))
        };
        return new Package(key,JsonSerializer.Serialize(manifest,Library.Format),bytes);
    }
#endif
}

internal record Slot(Guid Id,bool Enabled);
internal sealed class Library
{
    public static readonly JsonSerializerOptions Format=new(JsonSerializerDefaults.Web) { IncludeFields=true, MaxDepth=16 };
    internal byte[] Signer;
    public string Provider {get;set;}
    public string Model {get;set;}
    public bool Research {get;set;}=true;
    public string Effort {get;set;}="low";
    public bool Fast {get;set;}
    public string Ambition {get;set;}="low";
    // Read old profiles once. A write-only property keeps minutes out of new saves.
    public int Minutes {set=>Ambition=value switch {10=>"mid",15=>"high",_=>"low"};}
    public List<Job> History {get;set;}=new();
    public List<Guid> Trash {get;set;}=new();
    public Dictionary<string,string> TuningValues {get;set;}=new();
    internal static string SettingKey(Guid family,Option o)=>family.ToString("N")+"/"+o.Kind+"/"+o.Id;
    internal string Setting(Guid family,Option o)=>
        TuningValues.TryGetValue(SettingKey(family,o),out var value) && o.Valid(value)?value:o.Default;
    internal byte[] ResumeSettings(Guid? destination) {
        if(TuningValues.Count==0)return Array.Empty<byte>();
        var changes=new List<Adjustment>();
        foreach(var pair in Installed.Where(p=>p.Value.Enabled)) {
            var data=Details(pair.Value.Id);
            if(!data.AppliesTo(destination?.ToString("N")))continue;
            foreach(var option in Option.Parse(data.settings)) {
                string value=Setting(pair.Key,option);
                if(value!=option.Default)changes.Add(new Adjustment{family=data.Identity(),id=option.Id,value=value});
            }
        }
        return JsonSerializer.SerializeToUtf8Bytes(new Tuning{changes=changes.ToArray()},Format);
    }
    public Dictionary<Guid,Slot> Installed {get;set;}=new();
    public Dictionary<Guid,bool> Changes {get;set;}=new();
    public Guid? Scene {get;set;}
    public Guid? ResolveScene(Dictionary<Guid,Slot> slots) =>
        Scene is Guid id && slots.TryGetValue(id,out var slot) && slot.Enabled && Details(slot.Id).AddsScene ? id : null;
    public int Active()=>Installed.Values.Count(s=>s.Enabled);
    public Guid Family(Guid id)=>History.FirstOrDefault(j=>j.Id==id)?.Family()??id;
    public Job Draft(Guid? id,Guid? parent)=>History.FirstOrDefault(j=>j.Id==id && j.Parent==parent &&
        j is {Complete:true,CanResume:true,Stage:not "Ready",Kind:"gameplay",Trashed:false} && !Trash.Contains(j.Family()));
    public Job FinishedCreate(Job job)=>job.Parent!=null?null:History.Where(j=>j.Family()==job.Family() &&
        j is {Kind:"gameplay",Complete:true,Stage:"Ready",Trashed:false}).MaxBy(j=>j.Revision);
    public IEnumerable<PromptEdit> Retries(Job job)
    {
        if(job is not {Kind:"gameplay",Complete:true,Stage:not "Ready",Trashed:false} || Trash.Contains(job.Family()))
            yield break;
        if(FinishedCreate(job) is Job ready) {
            // Another attempt already delivered v1. Continue on published source.
            yield return new PromptEdit(job,ready.Id,Text:job.FollowUp?job.Prompt:"");
            yield break;
        }
        if(Draft(job.Id,job.Parent)!=null) {
            yield return new PromptEdit(job,job.Parent,job.Id);
            if(job.Resume==null) yield return new PromptEdit(job,job.Parent,job.Id,Text:job.Prompt);
        }
        if(job.Resume!=null) {
            // Replace a refinement on its input draft, never on the rejected
            // attempt or as a second copy of the same refinement.
            if((!job.CanResume || job.FollowUp) && Draft(job.Resume,job.Parent)!=null)
                yield return new PromptEdit(job,job.Parent,job.Resume,Text:job.FollowUp?job.Prompt:"");
        } else if(!job.CanResume) {
            yield return new PromptEdit(job,job.Parent,RetryOf:job.LocalOnly?job.RetryOf:job.Id,Text:job.Prompt);
        }
    }
    public Guid Head(Guid series)=>History.Where(j=>j.Family()==series && j.Kind=="gameplay" && j.Stage=="Ready").MaxBy(j=>j.Revision)?.Id
        ??throw new InvalidDataException("Source revision unavailable. Refresh History.");
    public void SafeMode() {
        Scene=null;
        foreach(var key in Installed.Keys.ToArray()) Installed[key]=Installed[key] with {Enabled=false};
        Save();
    }
    public string Conflict(Package p)=>Conflict(p.Id,p.Verify());
    public string Conflict(Guid id,Manifest data)
    {
        var family=Family(id);
        if(data.Identity()!=family.ToString("N")) return "Inconsistent mod identity";
        foreach(var pair in Installed) {
            if(pair.Key==family || !pair.Value.Enabled) continue;
            var other=Details(pair.Value.Id);
            // Independent destinations are never installed into the same level.
            if(data.AddsScene && (other.BaseOnly || other.AddsScene) || other.AddsScene && data.BaseOnly) continue;
            var conflict=data.Conflict(other);
            if(conflict!=null) return "Conflicts with "+other.title+" on "+conflict;
        }
        return null;
    }
    public Package[] ActiveSet(Dictionary<Guid,Slot> slots)=>ActiveSet(slots,ResolveScene(slots));
    public Package[] ActiveSet(Dictionary<Guid,Slot> slots,Guid? destination)
    {
        var packages=slots.Where(x=>x.Value.Enabled && Details(x.Value.Id).AppliesTo(destination?.ToString("N"))).Select(x=>{
            var package=Load(x.Value.Id,false);
            if(package.Verify().Identity()!=x.Key.ToString("N")) throw new InvalidDataException("Inconsistent mod identity.");
            return package;
        }).Where(p=>p.Metadata().AppliesTo(destination?.ToString("N"))).ToArray();
        if(destination!=null && !packages.Any(p=>p.Metadata().AddsScene)) throw new InvalidDataException("Scene unavailable.");
        var manifests=packages.Select(p=>p.Metadata()).ToArray();
        for(int i=0;i<manifests.Length;i++) for(int j=0;j<i;j++)
            if(manifests[i].Conflict(manifests[j]) is string target) throw new InvalidDataException("Conflict on "+target);
        return packages;
    }
    public void SetTrash(Guid id,bool trash)
    {
        Guid family=Family(id);
        string archive=Path.Combine(folder,"Trash",family.ToString("N"));
        Directory.CreateDirectory(archive);
        foreach(var revision in History.Where(j=>j.Family()==family).Select(j=>j.Id).Append(id).Distinct()) {
            string file=PathOf(revision), deleted=Path.Combine(archive,Path.GetFileName(file));
            if(trash && File.Exists(file)) File.Move(file,deleted,true);
            if(!trash && File.Exists(deleted)) File.Move(deleted,file,true);
        }
        Trash.Remove(family);
        if(trash) { Trash.Insert(0,family); Installed.Remove(family); }
        Pending.RemoveAll(key=>Family(key)==family);
        if(Review is Guid review && Family(review)==family) Review=null;
        var owned=History.FirstOrDefault(j=>j.Family()==family && j.Kind=="gameplay" && j.Stage=="Ready");
        if(owned!=null) {
            foreach(var pending in Changes.Keys.Where(k=>Family(k)==family).ToArray()) Changes.Remove(pending);
            Changes[owned.Id]=trash;
        }
        Save();
    }
    // Review keeps older single-result libraries readable. Pending is the persistent inbox.
    public Guid? Review {get;set;}
    public List<Guid> Pending {get;set;}=new();
    public IEnumerable<Job> ActiveJobs()=>History.Where(j=>!j.Complete);
    public bool Updating(Guid family)=>ActiveJobs().Any(j=>j.Family()==family);
    public void Dismiss(Guid id) {
        Pending.Remove(id);
        if(Review==id) Review=null;
        Save();
    }
    string folder;
    public string Frame(Guid id,int index)=>Path.Combine(folder,id.ToString("N")+"-"+index+".png");
    public string Cover(Guid id)=>Path.Combine(folder,id.ToString("N")+".png");
    public Job Current()=>History.FirstOrDefault();
    public static Library Open(string folder)
    {
        Directory.CreateDirectory(folder);
        var path=Path.Combine(folder,"library.json");
        var lib=File.Exists(path) ? JsonSerializer.Deserialize<Library>(File.ReadAllBytes(path),Format) : new Library();
        lib.folder=folder;
        if(lib.Review is Guid id && !lib.Pending.Contains(id)) lib.Pending.Add(id);
        return lib;
    }
    public static void Write(string path,string value)
    {
        File.WriteAllText(path+".new",value);
        File.Move(path+".new",path,true);
    }
    public void Save()=>Write(Path.Combine(folder,"library.json"),JsonSerializer.Serialize(this,Format));
    public void Record(Job job)
    {
        History.RemoveAll(j=>j.Id==job.Id);
        History.Insert(0,job);
        if(job.Complete && job.Stage=="Ready" && !Cached(job.Id) && !Trash.Contains(job.Family()) && !Pending.Contains(job.Id))
            Pending.Add(job.Id);
        Save();
    }
    // The cache wraps the signed wire payload in JSON. Program is Base64, the
    // nested manifest can expand to six bytes per escaped character, and the
    // remaining space covers the escaped proof, ID and JSON field names.
    internal const int MaxCacheBytes=4*((Wire.MaxProgram+2)/3)+6*Wire.MaxManifest+8192;
    string PathOf(Guid id)=>Path.Combine(folder,id.ToString("N")+".package");
    public bool Cached(Guid id)=>File.Exists(PathOf(id));
    // Cache only lightweight metadata for scrolling. Review, export and activation
    // always reopen the package and check the actual bytes.
    readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,(long Length,DateTime Time,Manifest Meta)> cards=new();
    public Manifest Details(Guid id,bool trash=false)
    {
        var path=PathOf(id);
        if(trash) path=Path.Combine(folder,"Trash",Family(id).ToString("N"),Path.GetFileName(path));
        var file=new FileInfo(path);
        if(!file.Exists) throw new InvalidDataException("Package not downloaded.");
        if(cards.TryGetValue(id,out var entry) && entry.Length==file.Length && entry.Time==file.LastWriteTimeUtc)
            return entry.Meta;
        var p=ReadPackage(path);
        if(p.Id!=id) throw new InvalidDataException("Wrong package identity.");
        p.Verify();
        var meta=p.Metadata();
        cards[id]=(file.Length,file.LastWriteTimeUtc,meta);
        return meta;
    }
    static void WritePackage(Package package,string path,bool replace)
    {
        string temp=path+"."+Guid.NewGuid().ToString("N")+".new";
        var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try {
            using(stream) {
                JsonSerializer.Serialize(stream,package,Format);
                if(stream.Length>MaxCacheBytes) throw new InvalidDataException("Encoded mod exceeds the local cache limit.");
            }
            File.Move(temp,path,replace);
        } finally {
            if(File.Exists(temp)) File.Delete(temp);
        }
    }
    internal string Stage(Package package)
    {
        var path=PathOf(package.Id)+"."+Guid.NewGuid().ToString("N")+".staging";
        WritePackage(package,path,false);
        return path;
    }
    internal void Finish(Package package,string staged,Manifest meta)
    {
        var target=PathOf(package.Id);
        File.Move(staged,target,true);
        var info=new FileInfo(target);
        cards[package.Id]=(info.Length,info.LastWriteTimeUtc,meta);
        if(!Pending.Contains(package.Id)) Pending.Add(package.Id);
        Review=package.Id;
        Save();
    }
    public void Cache(Package package)
    {
        package.Verify();
        WritePackage(package,PathOf(package.Id),true);
        cards.TryRemove(package.Id,out _);
        if(!Pending.Contains(package.Id)) Pending.Add(package.Id);
        Review=package.Id;
        Save();
    }
    Package ReadPackage(string path)
    {
        if(!File.Exists(path)) throw new InvalidDataException("Local package missing. Reconnect and review it from History.");
        using var file=File.OpenRead(path);
        if(file.Length>MaxCacheBytes) throw new InvalidDataException("Encoded mod exceeds the local cache limit.");
        return (JsonSerializer.Deserialize<Package>(file,Format)??throw new InvalidDataException("Invalid package.")) with {Signer=Signer};
    }
    public Package Load(Guid id,bool verify=true)
    {
        var p=ReadPackage(PathOf(id));
        if(p.Id!=id) throw new InvalidDataException("Wrong package identity.");
        if(verify) p.Verify();
        return p;
    }
#if MODLAB_DIRECT
    static Manifest Signed(Package package)
    {
        if(string.IsNullOrEmpty(package.Proof) || string.IsNullOrEmpty(package.Json) || package.Program==null ||
           Encoding.UTF8.GetByteCount(package.Json)>Wire.MaxManifest || !package.Metadata().Direct)
            throw new InvalidDataException("Select a signed Studio .package file.");
        return package.Verify();
    }
    public void Export(Guid id,string path)
    {
        if(!string.Equals(Path.GetExtension(path),".package",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Use the .package extension.");
        if(File.Exists(path)) throw new InvalidDataException("That file already exists. Choose another name.");
        var package=Load(id,false);
        Signed(package);
        WritePackage(package,path,false);
    }
    public Guid Import(string path)
    {
        var package=ReadPackage(path);
        var meta=Signed(package);
        Guid id=package.Id, family=Guid.ParseExact(meta.Identity(),"N");
        if(family==Guid.Empty)
            throw new InvalidDataException("Invalid mod identity.");
        if(Trash.Contains(family)) throw new InvalidDataException("Restore this mod from Trash before importing.");
        if(Updating(family)) throw new InvalidDataException("Wait for this update to finish before importing.");
        var existing=History.FirstOrDefault(j=>j.Id==id);
        if(existing!=null && (existing.Family()!=family || existing.Revision!=meta.revision || existing.Stage!="Ready"))
            throw new InvalidDataException("That revision conflicts with local history.");
        if(History.Any(j=>j.Family()==family && j.Id!=id && j.Revision==meta.revision && j.Stage=="Ready"))
            throw new InvalidDataException("This version already belongs to a different revision.");
        if(Cached(id)) {
            var local=Load(id);
            if(local.Json!=package.Json || !local.Program.AsSpan().SequenceEqual(package.Program))
                throw new InvalidDataException("A different package already has this identity.");
        }
        // The signed revision establishes content identity, never server authorship.
        // Imported work can be reviewed offline but gets no source or remote edit rights.
        var oldReview=Review;
        bool pending=Pending.Contains(id);
        if(existing==null)
            History.Insert(0,new Job(id,"",DateTimeOffset.UtcNow,"Ready",true,"shared",Series:family,Revision:meta.revision));
        try {
            if(!Cached(id)) Cache(package);
            else {
                if(!Pending.Contains(id)) Pending.Add(id);
                Review=id;
                Save();
            }
        } catch {
            if(existing==null) History.RemoveAll(j=>j.Id==id);
            Review=oldReview;
            if(!pending) Pending.Remove(id);
            throw;
        }
        return id;
    }
#endif
}

#if MODLAB_DIRECT
using System.Text.Json;
using System.Text.RegularExpressions;

static partial class Author
{
    // Snapshot IDs come from the authenticated owner's family query. Never resolve an AI-supplied path.
    sealed class RevisionArchive
    {
        readonly Dictionary<string,string> texts=new();
        readonly Dictionary<string,(ModelRequest Request,string Folder)> assets=new();
        readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> selected=new();
        readonly Dictionary<string,string> tiles=new();
        readonly List<string> pages=new();
        public object? Catalog=>pages.Count==0?null:new {pages=pages.Count,first=pages[0]};
        static bool Ordinary(string path)=> (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;
        static bool Safe(string path)=> File.Exists(path) && Ordinary(path);
        static bool Folder(string path)=>Directory.Exists(path) && Ordinary(path);
        public RevisionArchive(Job job,Job[] family,string store,string goal) {
            if(job.Parent==null && job.Resume==null) return;
            var entries=new List<string>();
            void Add(string path,string label) {
                if(!Safe(path) || new FileInfo(path).Length is not (>0 and <=8000000)) return;
                var key="T"+(texts.Count+1);
                texts.Add(key,path);
                entries.Add($"{label} {key} ({new FileInfo(path).Length} bytes)");
            }
            foreach(var old in family.Where(x=>x.Id!=job.Id && x.Owner==job.Owner && (x.Series??x.Id)==job.Series &&
                x.Complete && !x.Trashed && x.Kind=="gameplay" && !x.Stage.StartsWith("Declined",StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x=>Regex.IsMatch(goal,$@"(?i)\b(?:v|version|revision)\s*{x.Revision}\b"))
                .ThenByDescending(x=>x.Started)) {
                var dir=Path.Combine(store,old.Id.ToString("N"));
                if(!Folder(dir)) continue;
                var label=$"v{old.Revision} {old.Started:yyyy-MM-ddTHH:mm:ssZ} {(old.Stage=="Ready"?"released":"attempt")}";
                var published=Path.Combine(dir,"v1");
                var versions=Folder(published) && old.Stage=="Ready"?new[]{published,dir}:new[]{dir};
                var included=new HashSet<string>();
                foreach(var path in versions) {
                    var models=Path.Combine(path,"models");
                    if(!Folder(models)) continue;
                    foreach(var model in Directory.EnumerateDirectories(models).Where(Folder).OrderDescending()) {
                        string request=Path.Combine(model,"request.json"), receipt=Path.Combine(model,"ready");
                        if(!Safe(request) || new FileInfo(request).Length>20000) continue;
                        ModelRequest? m;
                        try {m=JsonSerializer.Deserialize<ModelRequest>(File.ReadAllText(request));ValidateRequests([m!]);}
                        catch(Exception e) when(e is JsonException or ModelIssue) {continue;}
                        if(m==null) continue;
                        if(Safe(receipt) && new FileInfo(receipt).Length<512) {
                            if(!included.Add(File.ReadAllText(receipt))) continue;
                            var key="H"+(assets.Count+1);
                            assets.Add(key,(m,model));
                            entries.Add($"{label} {(path==dir?"development":"shipped")} Restore {key} {JsonSerializer.Serialize(m)}");
                        }
                        foreach(string name in new[]{"recipe.json","edits.json","shape.json","material.json","pending.json"})
                            Add(Path.Combine(model,name),label+" "+m.id+" "+name);
                    }
                }
                if(versions.Length==2) {
                    foreach(string name in new[]{"source.json","views.json","art.json","models.json","manifest.json"})
                        Add(Path.Combine(published,name),label+" "+name);
                    var docs=Path.Combine(published,"Docs");
                    if(Folder(docs)) Add(Path.Combine(docs,"README.md"),label+" notes");
                }
                foreach(string file in Directory.EnumerateFiles(dir).Where(f=>Regex.IsMatch(Path.GetFileName(f),
                    @"^(checkpoint\.json|unit-[A-Za-z]+-[A-Fa-f0-9]+\.json|failed-polish-\d+\.json|attempts\.jsonl)$")))
                    Add(file,label+" "+Path.GetFileName(file));
                foreach(var file in Directory.EnumerateFiles(dir,"texture-*.png").Where(Safe))
                    tiles.TryAdd(Path.GetFileName(file),file);
            }
            var page=new System.Text.StringBuilder();
            foreach(var entry in entries) {
                if(page.Length+entry.Length>26000) {pages.Add(page.ToString());page.Clear();}
                page.AppendLine(entry);
            }
            if(page.Length>0) pages.Add(page.ToString());
        }
        public string? Tile(string name)=>tiles.GetValueOrDefault(name);
        public string Read(string command) {
            var args=command.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(args is ["@page",var p] && int.TryParse(p,out var n) && n>0 && n<=pages.Count) return pages[n-1];
            if(args is ["@read",var key,var offset] && texts.TryGetValue(key,out var path) &&
               int.TryParse(offset,out var from) && from>=0 && Safe(path)) {
                var content=File.ReadAllText(path);
                if(from<content.Length) return content.Substring(from,Math.Min(64000,content.Length-from));
            }
            throw new InvalidDataException("Unavailable development history reference.");
        }
        public ModelRequest Resolve(ModelRequest m) {
            if(m?.brief?.StartsWith("Restore H",StringComparison.Ordinal)!=true) return m!;
            if(!assets.TryGetValue(m.brief[8..].Trim(),out var source) || m.id!=source.Request.id)
                throw new InvalidDataException("Unknown original model. Check the revision and asset ID.");
            var key=Hash(JsonSerializer.Serialize(source.Request));
            if(selected.GetOrAdd(key,source.Folder)!=source.Folder)
                throw new InvalidDataException("Conflicting original model selections.");
            return source.Request;
        }
        public string? Original(string key)=>selected.GetValueOrDefault(key);
    }
}
#endif

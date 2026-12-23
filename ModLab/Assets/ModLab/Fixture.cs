using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
#if !MODLAB_SUPERVISOR
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
#endif

namespace ModLab
{
    [Serializable]
    internal sealed class PatchInfo
    {
        public string entry,mode,signature;
        public int args,fields;
    }

    [Serializable]
    internal sealed class CameraEffect
    {
        public string stage;
        public int divisor, phases, bounces;
        public bool trace,extended;
        public int[] size;
        [NonSerialized] public byte[] shader;
    }

    [Serializable]
    internal sealed class Manifest
    {
        public string id, address, platform, bundleHash, logicHash, coverHash;
        public string[] settings=null, gallery=null;
        public string title, summary, series, parent, game, implementation, changes;
        // These earlier signed Direct ABIs retain this build's binary contracts.
        public bool CompatibleWith(string version)=>game==version || (Direct &&
            (game=="24B486B5B615D3CEBB3908590CB59964A528205B5354EF3800738E59EC7B7414" ||
             game=="16FF7AAED0E94EAB8EEF1E5A9F41877CD4D368B3A0F0B40BB9C8D27B4B3C6173" ||
             game=="A5DB5D52FB2863C388B09D72555C86C9ABBB39DB232808FDBBFA7E81A76D6292" ||
             game=="449EEE8905AA4EE23AB77D9FBEFCA54A2E2935BF3CEEAC319C36CAF519B62C95" ||
             game=="64E3C5CF8846475682370FD75B62F8450BE9D4F9451CB18782179B853FFACEFA" ||
             game=="C667483A9022A9784948EF567E1EEDC872F5E8627376653934D64A7CD5A415B4" ||
             game=="AF7C8F541629F9D21287F17C6186EC1AFF86175FBD6491DDF4D203521E18B21E" ||
             game=="AF3FFC84F31B5AACA9931AFF027B17EA607FFBC29D45AF443DDDC5A7BE643D43" ||
             game=="CEE613C8A6C7A457B2F84573B0C4B1D03993E4A7A624893295062C2957685484" ||
             game=="4374B849BA59B39D0EF8F53FA828BF8102BB65B215E838C2813FB875753133A6" ||
             game=="D0D0062B92A06E7CA2F374486C695222A63B3E3A3D1C396367D7D5851A5E8B33" ||
             game=="8673FF2EB1E5BFFB6DB7E3351DA159172A0C8F6AB81C0FB4BB00B7CA7126B967" ||
             game=="AFA16E72282E2EB039CF4B7E62078E1CBE31C231051EE7B4A0AEF8791FC40AFE"));
        public string sceneMode;
        public float[] spawn;
        public bool AddsScene=>sceneMode=="add";
        public bool ReplacesScene=>sceneMode=="replace";
        public bool BaseOnly=>ReplacesScene || (!AddsScene && (uses.Contains("scene.playground") || replaces.Contains("scene.playground")));
        public bool AppliesTo(string destination)=>AddsScene ? Identity()==destination : destination==null || !BaseOnly;
        [NonSerialized] public Design content;
        [NonSerialized] public byte[] assembly;
        public bool[] animated;
        public int[] resolutions;
        public CameraEffect[] views;
        public string viewStage;
        public int divisor, phases, bounces;
        public bool trace,baked;
        [NonSerialized] public byte[][] shaders,images;
        public string[] modelIds;
        [NonSerialized] public byte[][] modelData;
        public bool Direct=>api==6;
        public string Identity()=>string.IsNullOrEmpty(series)?id.Substring(6):series;
        public PatchInfo[] entries;
        public string[] adds;
        public string[] uses, replaces;
        public int api, revision, bundleBytes, logicBytes;

        // Treat method names and source paths as aliases of a single script.
        static readonly string[] motionParts={"PlayerWalk","PlayerSprint","PlayerJump","PlayerGravity","PlayerMovement"};
        static readonly string[] cameraParts={"PlayerRoll","PlayerFov"};
        static readonly string[] playerParts=motionParts.Concat(cameraParts).Concat(new[]{
            "WalkInput","JumpInput","SprintInput","PlayerLook","PlayerGround","PlayerWall","PlayerAim",
            "PlayerPush","PlayerCollision","PlayerImpulse","PlayerMotion","CameraMotion"
        }).ToArray();
        static readonly string[] scriptNames=playerParts.Concat(new[]{"PropMotion","Spellbook","GameplayHud","LabPlayer","LevelItem","GameMod"}).ToArray();
        static string TargetKey(string raw) {
            string name=raw.Trim().Replace('\\','/');
            if(name.StartsWith("script:",StringComparison.OrdinalIgnoreCase)) name=name.Substring(7);
            name=name.Substring(name.LastIndexOf('/')+1);
            if(name.StartsWith("ModLab.Gameplay.",StringComparison.OrdinalIgnoreCase)) name=name.Substring(16);
            foreach(string type in scriptNames) {
                if(name.Equals(type,StringComparison.OrdinalIgnoreCase) || name.StartsWith(type+".",StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith(type+"_",StringComparison.OrdinalIgnoreCase)) return type+".cs";
            }
            return name.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)?name:raw.Trim();
        }
        // Existing full overrides bypass their smaller successors. Merely reading
        // Player or View does not claim every component of the persistent player.
        static System.Collections.Generic.IEnumerable<string> Claims(string[] keys,bool writing) {
            foreach(string raw in keys) {
                string key=TargetKey(raw);
                yield return key;
                string[] parts=key=="PlayerMotion.cs"?motionParts:key=="CameraMotion.cs"?cameraParts:
                    writing && key=="LabPlayer.cs"?playerParts:null;
                if(parts!=null) foreach(string part in parts) yield return part+".cs";
            }
        }
        public string Conflict(Manifest other)
        {
            if(Identity()==other.Identity()) return "Two revisions of the same mod";
            var mine=Claims(replaces,true);
            var theirs=Claims(other.replaces,true);
            var compare=StringComparer.OrdinalIgnoreCase;
            var conflict=mine.Intersect(theirs.Concat(Claims(other.uses,false)),compare)
                .Concat(theirs.Intersect(Claims(uses,false),compare)).FirstOrDefault();
            if(conflict!=null) return conflict;
            // A shared rigidbody is mutable. Any selected prop editor must be exclusive.
            bool Props(Manifest m)=>m.replaces.Any(t=>t.StartsWith("range-",StringComparison.Ordinal) || t.StartsWith("material:",StringComparison.Ordinal) || t.StartsWith("prefab:",StringComparison.Ordinal));
            if(Props(this) && other.replaces.Any(t=>t.StartsWith("prefab:")) || Props(other) && replaces.Any(t=>t.StartsWith("prefab:"))) return "shared prefab instances";
            if(Props(this) && other.replaces.Contains("props.physics") || Props(other) && replaces.Contains("props.physics")) return "props.physics";
            if(replaces.Any(t=>t.StartsWith("material:")) && other.replaces.Any(t=>t.StartsWith("range-")) ||
                other.replaces.Any(t=>t.StartsWith("material:")) && replaces.Any(t=>t.StartsWith("range-"))) return "shared scene materials";
            return null;
        }

        public void ValidateCode(string jobId=null)
        {
            Option.Parse(settings);
            if(gallery!=null && (gallery.Length>8 || gallery.Any(s=>s==null || s.Length!=64 || !s.All(Uri.IsHexDigit))))
                throw new InvalidDataException("Invalid revision gallery.");
            if (id==null || !id.StartsWith("logic.",StringComparison.Ordinal) || !Guid.TryParseExact(id.Substring(6),"N",out var key) ||
                (jobId!=null && key!=Guid.Parse(jobId)) || address!=id+"/v1/gameplay" || revision<1 || (series!=null && series.Length!=0 && !Guid.TryParseExact(series,"N",out _)) ||
#if MODLAB_DIRECT
                (api!=5 && api!=6) ||
#else
                api!=5 ||
#endif
                platform!="win-x64" ||
                uses==null || uses.Length<1 || uses.Length>256 || uses.Any(x=>string.IsNullOrEmpty(x) || x.Length>110) ||
                entries==null || entries.Any(p=>p==null) ||
                entries.Select(p=>p.entry).Distinct().Count()!=entries.Length || replaces==null || adds==null ||
                replaces.Length>100 || replaces.Any(x=>string.IsNullOrWhiteSpace(x)) ||
                adds.Length>90 || adds.Any(x=>string.IsNullOrEmpty(x) || x.Length>32) || logicBytes<1 || logicBytes>(Direct?256*1024*1024:196608) ||
                string.IsNullOrWhiteSpace(title) || title.Length>36 || string.IsNullOrWhiteSpace(summary) || summary.Length>112)
                throw new InvalidDataException("Invalid gameplay package.");
            if(!string.IsNullOrEmpty(sceneMode) && (!Direct ||
                (sceneMode!="global" && sceneMode!="add" && sceneMode!="replace") ||
                (ReplacesScene!=replaces.Contains("scene.playground")) ||
                (AddsScene && (spawn==null || spawn.Length!=4)) ||
                (spawn!=null && spawn.Length!=0 && (spawn.Length!=4 ||
                    spawn.Any(v=>float.IsNaN(v) || float.IsInfinity(v) || Math.Abs(v)>10000)))))
                throw new InvalidDataException("Invalid scene or spawn point.");
            foreach(var p in entries) {
                Router.Validate(p.entry,p.signature,p.args,p.fields);
                if(p.entry==ObjectRecipe.Entry?p.mode!="tick":p.mode!="replace" && p.mode!="prefix" && p.mode!="postfix")
                    throw new InvalidDataException("Invalid patch mode.");
            }
        }

        public ModSet VerifyCode(byte[] bytes)
        {
            ValidateCode();
            if (bytes.Length!=logicBytes || Hash(bytes)!=logicHash) throw new InvalidDataException("Gameplay payload changed.");
#if MODLAB_DIRECT
            if(Direct) {
                if(entries.Length!=0 || !uses.Contains("unity.direct"))
                    throw new InvalidDataException("Invalid direct mod declarations.");
                var parts=Encoding.ASCII.GetString(bytes).Split('|');
                int count=animated?.Length??0;
                // Legacy records remain readable for history and regeneration.
                if(views==null) views=string.IsNullOrEmpty(viewStage) || viewStage=="none"?Array.Empty<CameraEffect>():
                    new[]{new CameraEffect{stage=viewStage,trace=trace,divisor=divisor,size=new[]{64,64,64}}};
                if(baked && !ReplacesScene) throw new InvalidDataException("Invalid lighting declaration.");
                modelIds ??= Array.Empty<string>();
                if(resolutions==null) resolutions=animated?.Select(a=>a?512:1024).ToArray()??Array.Empty<int>();
                if(resolutions.Length!=count || resolutions.Any(v=>v<16 || v>16384) ||
                    parts.Length!=1+count*2+views.Length+modelIds.Length || parts[0].Length>196608) throw new InvalidDataException("Invalid material package.");
                modelData=ModelAsset.Unpack(modelIds,parts,1+count*2+views.Length);
                assembly=Convert.FromBase64String(parts[0]);
                shaders=new byte[count][];images=new byte[count][];
                for(int i=0;i<count;i++) {
                    var code=shaders[i]=Convert.FromBase64String(parts[1+i*2]);
                    if(code.Length<32 || code.Length>1048576 || Encoding.ASCII.GetString(code,0,4)!="DXBC")
                        throw new InvalidDataException("Invalid material shader.");
                    var image=images[i]=Convert.FromBase64String(parts[2+i*2]);
                    if(image.Length==0) continue;
                    int Size(int p)=>image[p]*16777216+image[p+1]*65536+image[p+2]*256+image[p+3];
                    if(image.Length<33 || image.Length>6291456 || Size(0)!=unchecked((int)0x89504e47) ||
                        Size(4)!=0x0d0a1a0a || Size(12)!=0x49484452 ||
                        Size(16)<64 || Size(16)>2048 || Size(20)<64 || Size(20)>2048)
                        throw new InvalidDataException("Invalid albedo image.");
                }
                for(int i=0;i<views.Length;i++) {
                    var v=views[i]??throw new InvalidDataException("Missing camera pass.");
                    v.shader=Convert.FromBase64String(parts[1+2*count+i]);
                    if((v.stage!="sky" && v.stage!="hdr" && v.stage!="post" && v.stage!="opaque" && v.stage!="transparent") ||
                       (v.extended && v.phases<2) || v.bounces<0 || v.bounces>8 || (v.bounces>0 && !v.trace) || v.phases<0 || v.phases>128 || v.divisor<1 || v.divisor>32 || v.size==null || v.size.Length!=3 || v.size.Any(n=>n<1 || n>2048) ||
                       v.shader.Length<32 || v.shader.Length>1048576 || Encoding.ASCII.GetString(v.shader,0,4)!="DXBC")
                        throw new InvalidDataException("Invalid view shader.");
                }
                if(assembly.Length<512 || assembly[0]!=77 || assembly[1]!=90) throw new InvalidDataException("Invalid assembly.");
                content=new Design();
                return new ModSet();
            }
#endif
            var (program,design)=Design.Decode(Encoding.ASCII.GetString(bytes));
            var set=program.Length==0 && !design.Empty ? new ModSet() : new ModSet(program);
            content=design;
            if(set.Parts.Length!=entries.Length || !design.Adds(set).SequenceEqual(adds) || !design.Replaces(set).SequenceEqual(replaces))
                throw new InvalidDataException("Review mismatch.");
            for(int i=0;i<entries.Length;i++) {
                var p=entries[i]; var code=set.Parts[i];
                if(code.Target!=p.entry || set.Modes[i]!=p.mode || code.Signature!=p.signature || code.BaseFields!=p.fields ||
                    code.Arguments!=p.args) throw new InvalidDataException("Changed patch.");
            }
            if(!design.Uses(set).SequenceEqual(uses))
                throw new InvalidDataException("Changed capabilities.");
            return set;
        }

        static string Hash(byte[] data)
        {
            using var hash=SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(data)).Replace("-","");
        }

#if !MODLAB_SUPERVISOR
        public async Task<ModSet> LoadCode(string path)
        {
            ValidateCode();
            var rm=Addressables.ResourceManager;
            if (!rm.ResourceProviders.Any(p=>p.ProviderId==typeof(TextDataProvider).FullName))
                rm.ResourceProviders.Add(new TextDataProvider());
            var map=new ResourceLocationMap(id);
            map.Add(address,new ResourceLocationBase(address,path,typeof(TextDataProvider).FullName,typeof(string)));
            Addressables.AddResourceLocator(map);
            try {
                if (!map.Locate(address,typeof(string),out var entries)) throw new InvalidDataException("Missing gameplay program.");
                var handle=rm.ProvideResource<string>(entries[0]);
                try {
                    string rule=await handle.Task;
                    if (rule==null) throw new InvalidDataException("Unreadable gameplay program.");
                    return VerifyCode(Encoding.UTF8.GetBytes(rule));
                } finally { rm.Release(handle); }
            } finally { Addressables.RemoveResourceLocator(map); }
        }

        public void Validate()
        {
            if (id!="lab.strafe" || address!="lab.strafe/v1/description" || revision!=1 ||
                api!=1 || platform!="win-x64" || uses==null || !uses.SequenceEqual(new[]{"input.q","movement.impulse"}) ||
                replaces==null || replaces.Length!=0 || bundleBytes<1 || bundleBytes>1024*1024 || logicBytes<1 || logicBytes>256)
                throw new InvalidDataException("Incompatible fixture or undeclared capabilities.");
#if !UNITY_EDITOR
            var pin=File.ReadAllLines(Path.Combine(Application.streamingAssetsPath,"fixture.sha256"));
            if (pin.Length!=2 || pin[0]!=bundleHash || pin[1]!=logicHash)
                throw new InvalidDataException("Fixture does not match this build. Use the matching host.");
#endif
        }
        public void Verify(byte[] bundle,byte[] logic)
        {
            Validate();
            if (bundle.Length!=bundleBytes || logic.Length!=logicBytes || Hash(bundle)!=bundleHash || Hash(logic)!=logicHash)
                throw new InvalidDataException("Damaged download. No changes applied.");
        }

        public async Task<string> ReadDescriptor(string localBundle)
        {
            // Build a local Addressables locator from the verified one-entry catalog.
            var rm=Addressables.ResourceManager;
            if (!rm.ResourceProviders.Any(p=>p is AssetBundleProvider)) rm.ResourceProviders.Add(new AssetBundleProvider());
            if (!rm.ResourceProviders.Any(p=>p is BundledAssetProvider)) rm.ResourceProviders.Add(new BundledAssetProvider());
            var file=new ResourceLocationBase(id,localBundle,typeof(AssetBundleProvider).FullName,typeof(IAssetBundleResource));
            file.Data=new AssetBundleRequestOptions { BundleName=id, UseUnityWebRequestForLocalBundles=false };
            var text=new ResourceLocationBase(address,"description",typeof(BundledAssetProvider).FullName,typeof(TextAsset),file);
            var map=new ResourceLocationMap(id);
            map.Add(address,text);
            Addressables.AddResourceLocator(map);
            try {
                if (!map.Locate(address,typeof(TextAsset),out var entries)) throw new InvalidDataException("Missing description.");
                var handle=rm.ProvideResource<TextAsset>(entries[0]);
                try {
                    var asset=await handle.Task;
                    if (!asset || !asset.text.StartsWith("Side step")) throw new InvalidDataException("Wrong bundle.");
                    return asset.text.Trim();
                } finally { rm.Release(handle); }
            } finally { Addressables.RemoveResourceLocator(map); }
        }
#endif
    }
}

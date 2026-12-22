#nullable disable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace ModLab
{
    [Serializable]
    public sealed class Element
    {
        public string label, target, shape, color, accent, pattern, action;
        public float[] position, rotation, size, vertices;
        public int[] triangles;
        public int parent, slot;
        public bool solid;
        public float speed, radius, strength, metallic, gloss;

        public void Validate(int index)
        {
            bool Range(float v,float lo,float hi)=>v>=lo && v<=hi;
            bool Vector(float[] a,float min,float max)=>a!=null && a.Length==3 && a.All(v=>Range(v,min,max));
            bool Match(string s,string pattern)=>s!=null && s.Length<=64 && Regex.IsMatch(s,@"\A(?:"+pattern+@")\z",RegexOptions.CultureInvariant);
            if(!Match(label,"[A-Za-z0-9][A-Za-z0-9 -]{0,31}") ||
               !Match(target,"new|range-[0-9]{3,6}|prefab:[A-Za-z0-9-]{1,32}|material:Surface-[A-F0-9]{6}|spell:[1-9]") ||
               !Match(shape,"box|ball|capsule|cylinder|cone|ring|lathe|mesh|paint|remove|spell") ||
               !Match(color,"[0-9a-fA-F]{6}") || !Match(accent,"[0-9a-fA-F]{6}") ||
               !Match(pattern,"flat|stripes|checks|marble|grain|dots|scales|glow") ||
               !Match(action,"none|spin|float|orbit|collect|pulse|burst|fire|ice|pull|push|bounce|vector") ||
               !Vector(position,-150,150) || !Vector(size,.005f,180) || !Vector(rotation,-360,360) ||
               !Range(speed,-180,180) || !Range(radius,0,48) || !Range(strength,0,100) ||
               !Range(gloss,0,1) || !Range(metallic,0,1) || parent < -1 || parent>=index || slot<0 || slot>255)
                throw new InvalidDataException("Invalid model element, transform or surface.");
            if((shape=="spell")!=target.StartsWith("spell:",StringComparison.Ordinal) ||
               ((shape=="paint" || shape=="remove") && target=="new") ||
               (target.StartsWith("material:",StringComparison.Ordinal) && shape!="paint") ||
               (parent>=0 && target!="new") || (shape=="spell" && !new[]{"fire","ice","pull","push","bounce"}.Contains(action)))
                throw new InvalidDataException("Invalid replacement or spell.");
            if(vertices==null || triangles==null || vertices.Length>1536 || triangles.Length>3072 ||
               vertices.Any(v=>!Range(v,-16,16))) throw new InvalidDataException("Invalid geometry.");
            if(shape=="mesh") {
                if(vertices.Length<9 || vertices.Length%3!=0 || triangles.Length<3 || triangles.Length%3!=0 ||
                   triangles.Any(i=>i<0 || i>=vertices.Length/3)) throw new InvalidDataException("Bad triangle indices.");
            } else if(shape=="lathe") {
                if(vertices.Length<4 || vertices.Length>128 || vertices.Length%2!=0 ||
                   vertices.Where((v,i)=>i%2==0).Any(v=>v<0)) throw new InvalidDataException("Invalid lathe profile.");
            } else if(vertices.Length+triangles.Length!=0) throw new InvalidDataException("Unexpected mesh coordinates.");
        }
    }

    [Serializable]
    public sealed class Design
    {
        public bool fresh,traversal;
        public Element[] parts=Array.Empty<Element>();
        public bool ChangesLevel=>fresh || parts.Any(p=>p.shape!="spell");
        public bool Empty=>!traversal && !fresh && parts.Length==0;
        public void Validate()
        {
            if(parts==null || parts.Length>80 || parts.Any(p=>p==null)) throw new InvalidDataException("Use at most 80 model parts.");
            var seen=new HashSet<string>();
            for(int i=0;i<parts.Length;i++) {
                var part=parts[i];
                part.Validate(i);
                if(part.target!="new" && !seen.Add(part.target)) throw new InvalidDataException("Duplicate replacement.");
                if(fresh && part.target!="new" && part.shape!="spell") throw new InvalidDataException("A fresh level cannot edit old objects.");
                if(part.parent>=0 && (parts[part.parent].target.StartsWith("prefab:") || new[]{"paint","remove","spell"}.Contains(parts[part.parent].shape)))
                    throw new InvalidDataException("Invalid parent.");
            }
            if(fresh && !parts.Any(p=>p.solid && p.shape!="spell")) throw new InvalidDataException("New level needs a walkable floor.");
        }
        public string[] Uses(ModSet code,Func<GameCode,string[]> resolve=null)
        {
            var uses=code.Parts.SelectMany(p=>p.Dependencies(resolve!=null?resolve(p):Router.Validate(p.Target,p.Signature,p.Arguments,p.BaseFields))).ToList();
            if(traversal) uses.Add("input.sprint");
            if(!Empty) uses.Add("gameplay.design");
            if(ChangesLevel && !fresh) uses.Add("scene.playground");
            if(ChangesLevel) uses.Add("materials.surface");
            foreach(var p in parts.Where(p=>p.target!="new")) uses.Add(p.target);
            if(code.World!=null) uses.Add("scene.playground");
            if(uses.Any(u=>u.StartsWith("bodies.",StringComparison.Ordinal))) uses.Add("props.physics");
            return uses.Distinct().ToArray();
        }
        public string[] Replaces(ModSet code)
        {
            var result=code.Parts.Where(p=>!p.IsAddition).Select(p=>p.Target).ToList();
            if(traversal) result.AddRange(new[]{"PlayerMotion.Velocity","CameraMotion.Roll"});
            if(fresh) result.Add("scene.playground");
            result.AddRange(parts.Where(p=>p.target!="new").Select(p=>p.target));
            if(code.World!=null && code.World.Uses.Any(u=>u.StartsWith("bodies.",StringComparison.Ordinal))) result.Add("props.physics");
            return result.ToArray();
        }
        public string[] Adds(ModSet code)=>code.Parts.SelectMany(p=>p.Recipes.Select(r=>r.Label))
            .Concat(parts.Where(p=>p.target=="new" || p.shape=="spell").Select(p=>p.label)).Distinct().ToArray();
        public static string Encode(string program,string json)=>program+"\n@design:"+Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        public static (string,Design) Decode(string text)
        {
            int offset=text.IndexOf("\n@design:",StringComparison.Ordinal);
            if(offset<0) return (text,new Design());
            var json=Encoding.UTF8.GetString(Convert.FromBase64String(text.Substring(offset+9)));
#if UNITY_5_3_OR_NEWER
            var design=UnityEngine.JsonUtility.FromJson<Design>(json);
#else
            var design=System.Text.Json.JsonSerializer.Deserialize<Design>(json,new System.Text.Json.JsonSerializerOptions{IncludeFields=true,MaxDepth=10});
#endif
            if(design==null) throw new InvalidDataException("No content.");
            design.Validate();
            return (text.Substring(0,offset),design);
        }
    }
}

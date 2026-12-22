using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

record Target(string Id,string Signature,string Filename,string Source,MethodDeclarationSyntax Method,
    string[] Fields,string[] Parameters)
{
    public static Target World()
    {
        const string source="""
            using UnityEngine;
            namespace ModLab.Gameplay
            {
                public sealed class WorldScript
                {
                    public int Tick(Vector3 feet, Vector3 eye, Vector3 forward, Vector3 right, Vector3 aim,
                        Vector3 hit, Vector3 normal, bool fire, bool grounded, float dt)
                    {
                        return 0;
                    }
                }
            }
            """;
        var method=CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
        var args=method.ParameterList.Parameters.Select(p=>p.Identifier.Text).ToArray();
        if(!args.SequenceEqual(ModLab.ObjectRecipe.Inputs)) throw new InvalidDataException("Object contract drift.");
        return new Target(ModLab.ObjectRecipe.Entry,ModLab.ObjectRecipe.Signature,"WorldScript.cs",source,method,Array.Empty<string>(),args);
    }

    public static Target[] Available(string path)=>Discover(path).Append(World()).ToArray();

    public static string Type(string type)=>type switch {
        "float"=>"x", "int"=>"Integer", "bool"=>"Flag", "Vector3"=>"Vector", _=>""
    };
    public static Target[] Discover(string path)
    {
        var result=new List<Target>();
        foreach(var file in Directory.GetFiles(path,"*.cs").OrderBy(f=>f,StringComparer.Ordinal)) {
            string source=File.ReadAllText(file).Replace("\r","");
            var root=CSharpSyntaxTree.ParseText(source).GetCompilationUnitRoot();
            if(root.ContainsDiagnostics) throw new InvalidDataException("Invalid gameplay source.");
            foreach(var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>()) {
                if(type.Parent is not BaseNamespaceDeclarationSyntax ns || ns.Name.ToString()!="ModLab.Gameplay" ||
                    type.BaseList!=null || type.TypeParameterList!=null) continue;
                var fields=type.Members.OfType<FieldDeclarationSyntax>().Where(f=>!f.Modifiers.Any(SyntaxKind.StaticKeyword)
                    && !f.Modifiers.Any(SyntaxKind.ReadOnlyKeyword) && !f.Modifiers.Any(SyntaxKind.ConstKeyword)).ToArray();
                if(fields.Any(f=>Type(f.Declaration.Type.ToString())=="")) continue;
                var names=fields.SelectMany(f=>f.Declaration.Variables.Select(v=>v.Identifier.Text)).ToArray();
                foreach(var m in type.Members.OfType<MethodDeclarationSyntax>()) {
                    if(!m.Modifiers.Any(SyntaxKind.PublicKeyword) || m.Modifiers.Any(SyntaxKind.StaticKeyword) ||
                        m.TypeParameterList!=null || m.Body==null || Type(m.ReturnType.ToString())=="" ||
                        m.ParameterList.Parameters.Any(p=>p.Modifiers.Count!=0 || Type(p.Type!.ToString())=="")) continue;
                    string id=type.Identifier.Text+"."+m.Identifier.Text;
                    var args=m.ParameterList.Parameters.Select(p=>p.Identifier.Text).ToArray();
                    if(result.Any(t=>t.Id==id) || args.Length>20 || names.Length>16)
                        throw new InvalidDataException("Overloaded or oversized gameplay method "+id);
                    string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("ml3.1\n"+id+"\n"+source)));
                    result.Add(new Target(id,hash,Path.GetFileName(file),source,m,names,args));
                }
            }
        }
        if(result.Count==0) throw new InvalidDataException("No ordinary gameplay methods discovered.");
        return result.ToArray();
    }

    static string Unpack(string type,string name)=>Type(type) switch {
        "Vector"=>$"new UnityEngine.Vector3({name}.x,{name}.y,{name}.z)",
        "Flag"=>$"({name}.x!=0)", "Integer"=>$"(int){name}.x", _=>name+".x"
    };

    string Guard()
    {
        string Pack(IEnumerable<string> items)=>string.Join(",",items.Select(x=>"global::ModLab.Router.Pack("+x+")"));
        var owner=(ClassDeclarationSyntax)Method.Parent!;
        var writes=new StringBuilder();
        for(int i=0;i<Fields.Length;i++) {
            var field=owner.Members.OfType<FieldDeclarationSyntax>().Single(f=>f.Declaration.Variables.Any(v=>v.Identifier.Text==Fields[i]));
            writes.Append("this.").Append(Fields[i]).Append('=').Append(Unpack(field.Declaration.Type.ToString(),"__fields["+i+"]")).AppendLine(";");
        }
        return $$"""
            if (global::ModLab.Router.Matches("{{Id}}")) {
                var __fields=new global::ModLab.Number[] { {{Pack(Fields.Select(n=>"this."+n))}} };
                if (global::ModLab.Router.Run("{{Id}}",this, new global::ModLab.Number[] { {{Pack(Parameters)}} }, __fields, out var __value)) {
                    {{writes}}
                    return {{Unpack(Method.ReturnType.ToString(),"__value")}};
                }
            }
            """;
    }

    string DirectHook(StringBuilder copies)
    {
        var type=(ClassDeclarationSyntax)Method.Parent!;
        var parameters=Method.ParameterList.Parameters.Select(p=>p.Type+" "+p.Identifier.Text).ToList();
        foreach(var name in Fields) {
            var field=type.Members.OfType<FieldDeclarationSyntax>().Single(f=>f.Declaration.Variables.Any(v=>v.Identifier.Text==name));
            parameters.Add("ref "+field.Declaration.Type+" "+name);
        }
        string hook=Id.Replace('.','_');
        copies.AppendLine($"public virtual {Method.ReturnType} {hook}({string.Join(", ",parameters)}) {Method.Body}");
        string args=string.Join(",",Parameters.Concat(Fields.Select(n=>"ref this."+n)));
        return $"if(global::ModLab.GameMod.Route(\"{hook}\") is {{ }} __direct) return __direct.{hook}({args});\n";
    }

    public static void Weave(string directory,string export,bool direct=false)
    {
        var targets=Discover(export);
        var copies=new StringBuilder();
        foreach(var group in targets.GroupBy(t=>t.Filename)) {
            string path=Path.Combine(directory,group.Key);
            string text=group.First().Source;
            if(File.ReadAllText(path).Replace("\r","")!=text) throw new InvalidDataException("Stale build copy "+group.Key);
            foreach(var t in group.OrderByDescending(t=>t.Method.Body!.OpenBraceToken.Span.End))
                text=text.Insert(t.Method.Body!.OpenBraceToken.Span.End,"\n"+(direct?"#if MODLAB_DIRECT && !UNITY_EDITOR\n"+t.DirectHook(copies)+"#endif\n":"")+t.Guard()+"\n");
            File.WriteAllText(path,text);
        }
        if(direct) copies.AppendLine("internal static readonly System.Collections.Generic.HashSet<string> GameplayHooks = new System.Collections.Generic.HashSet<string> {"+
            string.Join(",",targets.Select(t=>"nameof("+t.Id.Replace('.','_')+")"))+"};");
        if(direct) File.WriteAllText(Path.Combine(directory,"GameHooks.cs"),
            "#if MODLAB_DIRECT && !UNITY_EDITOR\nusing UnityEngine;\nnamespace ModLab { public abstract partial class GameMod {\n"+copies+"} }\n#endif\n");
        string rows=string.Join("\n",targets.Select(t=>$"if(id==\"{t.Id}\") {{ valid=signature==\"{t.Signature}\" && args=={t.Parameters.Length} && fields=={t.Fields.Length}; parameters=\"{string.Join(",",t.Parameters)}\"; return; }}"));
        File.WriteAllText(Path.Combine(directory,"GeneratedRoutes.cs"),
            "namespace ModLab { internal static partial class Router { static partial void Resolve(string id,string signature,int args,int fields,ref bool valid,ref string parameters) {\n"+rows+"\n} } }");
        Console.WriteLine("Woven gameplay methods: "+string.Join(", ",targets.Select(t=>t.Id)));
    }
}

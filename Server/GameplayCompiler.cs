using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mono.Cecil;
using Mono.Cecil.Cil;
using ModLab;
using Op=ModLab.GameCode.Op;

record Proposal(string decision,string title,string summary,string target,string body,string fields,string helpers,string docs,ObjectRecipe[]? objects=null,string mode="replace");
record Compiled(string Payload,string Copy,string Helpers);

static class GameplayCompiler
{
    static InvalidDataException Error(string s)=>new InvalidDataException(s);
    static bool Supported(TypeReference t)=>t.FullName is "System.Single" or "System.Int32" or "System.Boolean" or "UnityEngine.Vector3";
    static void Limit(string s) {
        if(s==null || s.Length>6000 || s.Contains('#') || s.Count(c=>c is '(' or '{' or '[' or '!')>250)
            throw Error("Reduce source size and nesting. Directives are forbidden.");
    }
    static string ApiSource(bool tick)
    {
        string Type(char c)=>c switch {'i'=>"int",'f'=>"float",'v'=>"Vector3",'b'=>"bool",_=>"void"};
        var source="using UnityEngine; namespace ModLab.Gameplay { public static class World {";
        if(tick) source+="public static void Spawn(int template,Vector3 center,Vector3 angles,Vector3 velocity,Vector3 spin){} public static void Clear(){}";
        foreach(var op in Enum.GetValues<Effect>()) {
            if(!tick && op>Effect.StoreVector) break;
            var sig=ModApi.Types[(int)op];
            string args=string.Join(",",sig.Skip(1).Select((c,i)=>Type(c)+" a"+i));
            source+=" public static "+Type(sig[0])+" "+op+"("+args+")"+(sig[0]=='-'?"{}":"=>default;");
        }
        return source+"}}";
    }
    public static Compiled[] BuildSet(Target[] targets,Proposal[] patches,string refs)
    {
        var catalog=patches.Select(p=>targets.Single(t=>t.Id==p.target)).ToArray();
        var compiled=patches.Select((p,i)=>Build(catalog[i],p,refs,false)).ToArray();
        var set=new ModSet(string.Join(ModSet.Separator,compiled.Select((r,i)=>patches[i].mode+"\n"+r.Payload)));
        var others=catalog.Select((t,i)=>(t,code:set.Parts[i])).Where(x=>!x.code.IsAddition)
            .OrderBy(x=>x.t.Id switch {
                "PropMotion.Acceleration"=>0,"PlayerMotion.Velocity"=>1,"CameraMotion.Roll"=>2,"CameraMotion.FieldOfView"=>3,_=>4
            }).ToArray();
        if(set.World!=null) ProbeWorld(set.World,others);
        else {
            foreach(var (target,code) in others) Probe(code,target);
            if(others.Length>1) ProbeView(null,"wall",others);
        }
        return compiled;
    }

    public static Compiled Build(Target t,Proposal edit,string refs,bool probe=true)
    {
        Limit(edit.body); Limit(edit.fields); Limit(edit.helpers);
        if(SyntaxFactory.ParseStatement(edit.body) is not BlockSyntax block || block.ContainsDiagnostics)
            throw Error("Return a complete braced C# method body.");
        var fields=SyntaxFactory.ParseCompilationUnit("class Extra {\n"+edit.fields+"\n}");
        if(fields.ContainsDiagnostics || fields.Members.Count!=1 || fields.Members[0] is not ClassDeclarationSyntax extra ||
            extra.Members.Any(m=>m is not FieldDeclarationSyntax f || Target.Type(f.Declaration.Type.ToString())=="" ||
                f.Modifiers.Any(x=>!x.IsKind(SyntaxKind.PrivateKeyword)) || f.Declaration.Variables.Any(v=>v.Initializer!=null)))
            throw Error("Only uninitialized private float, Vector3, int or bool fields.");
        var parent=(ClassDeclarationSyntax)t.Method.Parent!;
        if(edit.mode=="prefix") {
            if(block.DescendantNodes().OfType<ReturnStatementSyntax>().Any()) throw Error("Prefix must fall through.");
            block=t.Method.Body!.WithStatements(t.Method.Body.Statements.Insert(0,block));
        } else if(edit.mode=="postfix") {
            var original=t.Method.Body!;
            block=original.ReplaceNodes(original.DescendantNodes().OfType<ReturnStatementSyntax>(),
                (r,_)=>SyntaxFactory.Block(SyntaxFactory.ParseStatement(t.Method.ReturnType+" result = "+r.Expression+";"),block));
        }
        var updated=parent.ReplaceNode(t.Method,t.Method.WithBody(block)).AddMembers(extra.Members.ToArray());
        var root=parent.SyntaxTree.GetRoot().ReplaceNode(parent,updated);
        string copy=root.NormalizeWhitespace().ToFullString();
        string helpers="using UnityEngine;\nnamespace ModLab.Gameplay {\npublic static class ExtraLogic {\n"+edit.helpers+"\n}\n}";
        var tree=CSharpSyntaxTree.ParseText(helpers);
        if(tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Count()!=1 ||
            tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().First().Members.Any(m=>m is not MethodDeclarationSyntax) ||
            tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>().Count()!=1)
            throw Error("Helpers must be static methods only.");
        var references=new[]{"netstandard.dll","UnityEngine.CoreModule.dll","UnityEngine.InputLegacyModule.dll"}
            .Select(name=>MetadataReference.CreateFromFile(Path.Combine(refs,name)));
        var trees=new List<SyntaxTree> {CSharpSyntaxTree.ParseText(copy),tree};
        bool addition=t.Id==ObjectRecipe.Entry;
        trees.Add(CSharpSyntaxTree.ParseText(ApiSource(addition)));
        if(!addition && edit.objects is {Length:>0}) throw Error("Object recipes require the WorldScript.Tick entry.");
        var compilation=CSharpCompilation.Create("Candidate",trees,references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,optimizationLevel:OptimizationLevel.Release,
                concurrentBuild:false,allowUnsafe:false));
        using var bytes=new MemoryStream();
        var result=compilation.Emit(bytes);
        if(!result.Success) throw Error(string.Join(" ",result.Diagnostics.Where(d=>d.Severity==DiagnosticSeverity.Error).Take(2).Select(d=>d.GetMessage())));
        bytes.Position=0;
        using var module=ModuleDefinition.ReadModule(bytes);
        var owner=module.GetType("ModLab.Gameplay."+t.Id.Split('.')[0]);
        var method=owner.Methods.Single(m=>m.Name==t.Method.Identifier.Text);
        var fieldNames=t.Fields.Concat(extra.Members.Cast<FieldDeclarationSyntax>().SelectMany(f=>f.Declaration.Variables.Select(v=>v.Identifier.Text))).ToArray();
        var methods=new List<MethodDefinition>{method};
        methods.AddRange(module.GetType("ModLab.Gameplay.ExtraLogic").Methods);
        if(methods.Count>8 || fieldNames.Length>32) throw Error("Too many fields or helper methods.");
        var chunks=new List<string>{"ML3",t.Id,t.Signature,t.Fields.Length.ToString(),fieldNames.Length.ToString()};
        foreach(var fn in methods) chunks.Add(Translate(fn,methods,fieldNames,owner));
        string payload=(addition && edit.objects is {Length:>0}?ObjectRecipe.Header(edit.objects??Array.Empty<ObjectRecipe>()):"")+string.Join("|",chunks);
        var code=new GameCode(payload);
        if(probe) Probe(code,t);
        return new Compiled(payload,copy,tree.GetRoot().NormalizeWhitespace().ToFullString());
    }

    static string Translate(MethodDefinition fn,List<MethodDefinition> methods,string[] fields,TypeDefinition owner)
    {
        if(!fn.HasBody || fn.HasGenericParameters || fn.Body.HasExceptionHandlers || !Supported(fn.ReturnType) ||
            fn.Parameters.Any(p=>!Supported(p.ParameterType)) || fn.Body.Variables.Any(v=>!Supported(v.VariableType)) ||
            (fn!=methods[0] && !fn.IsStatic)) throw Error("Expected plain numeric or Vector3 locals and static helpers.");
        var code=fn.Body.Instructions;
        var indices=new Dictionary<Instruction,int>();
        var ops=new List<(Op op,string data,Instruction? branch)>();
        void Add(Op op,int n=0)=>ops.Add((op,n.ToString(CultureInfo.InvariantCulture),null));
        void Const(float num)=>ops.Add((Op.Const,num.ToString("R",CultureInfo.InvariantCulture),null));
        void Vector(int x,int y,int z) {Const(x);Const(y);Const(z);Add(Op.Vec);}
        foreach(var ins in code) {
            indices[ins]=ops.Count;
            string name=ins.OpCode.Name;
            if(name.EndsWith(".s")) name=name[..^2];
            object operand=ins.Operand;
            int Index()=>operand switch {ParameterDefinition p=>p.Index+(fn.IsStatic?0:1),VariableDefinition v=>v.Index,_=>name[^1]-'0'};
            if(name.StartsWith("ldarg")) {
                int i=Index()-(fn.IsStatic?0:1);
                if(i<0) Add(Op.This); else Add(Op.Arg,i);
            }
            else if(name=="starg") Add(Op.SetArg,Index()-(fn.IsStatic?0:1));
            else if(name=="ldloca") Add(Op.Address,Index());
            else if(name.StartsWith("ldloc")) Add(Op.Load,Index());
            else if(name.StartsWith("stloc")) Add(Op.Store,Index());
            else if(name.StartsWith("ldc.i4")) Const(operand==null?(name=="ldc.i4.m1"?-1:Index()):Convert.ToInt32(operand));
            else if(name=="ldc.r4") Const((float)operand);
            else if(name is "ldfld" or "ldflda" or "stfld") {
                var field=(FieldReference)operand;
                if(field.DeclaringType.FullName=="UnityEngine.Vector3" && name=="ldfld") {
                    Add(field.Name switch {"x"=>Op.X,"y"=>Op.Y,"z"=>Op.Z,_=>throw Error("Unsupported vector field.")});
                } else {
                    int index=Array.IndexOf(fields,field.Name);
                    if(field.DeclaringType.FullName!=owner.FullName || index<0) throw Error("Use own fields only. Construct new vectors to change components.");
                    Add(name=="stfld"?Op.Set:Op.Field,index);
                }
            }
            else if(operand is Instruction dest) {
                string br=name.Replace(".un","");
                if(br=="bne") br="Bne";
                if(!Enum.TryParse<Op>(br,true,out var op) || op<Op.Br || op>Op.Ble) throw Error("Unsupported branch.");
                ops.Add((op,"",dest));
            }
            else if(name is "call" or "newobj") {
                var call=(MethodReference)operand;
                string type=call.DeclaringType.FullName;
                int helper=methods.FindIndex(m=>m.FullName==call.FullName);
                if(helper>methods.IndexOf(fn)) {Add(Op.Call,helper);continue;}
                if(type=="ModLab.Gameplay.World") {
                    if(Enum.TryParse<Effect>(call.Name,out var effect) && Enum.IsDefined(effect))
                        Add(Op.Api,(int)effect);
                    else Add(call.Name switch {"Spawn"=>Op.Spawn, "Clear"=>Op.ClearOwned, _=>throw Error("Unknown object operation.")});
                } else if(type=="UnityEngine.Vector3") {
                    switch(call.Name) {
                        case "get_up":Vector(0,1,0);break;
                        case "get_down":Vector(0,-1,0);break;
                        case "get_right":Vector(1,0,0);break;
                        case "get_left":Vector(-1,0,0);break;
                        case "get_forward":Vector(0,0,1);break;
                        case "get_back":Vector(0,0,-1);break;
                        case "get_zero":Vector(0,0,0);break;
                        case "get_one":Vector(1,1,1);break;
                        default:
                            Add(call.Name switch {
                                ".ctor" when call.Parameters.Count==3=>name=="newobj"?Op.Vec:Op.Construct,
                                "get_magnitude"=>Op.Length,"get_sqrMagnitude"=>Op.Length2,"get_normalized"=>Op.Unit,
                                "op_Addition"=>Op.Add,"op_Subtraction"=>Op.Sub,"op_UnaryNegation"=>Op.Neg,
                                "op_Multiply"=>Op.Mul,"op_Division"=>Op.Div,"Dot"=>Op.Dot,"Cross"=>Op.Cross,
                                "Distance"=>Op.Distance,"ClampMagnitude"=>Op.Limit,"Lerp"=>Op.Lerp,
                                "LerpUnclamped"=>Op.LerpRaw,"MoveTowards"=>Op.Approach,
                                _=>throw Error("Unsupported Vector3 call "+call.Name+". Use expressions instead of mutating components.")
                            }); break;
                    }
                } else if(type=="UnityEngine.Mathf" && call.Parameters.All(p=>Supported(p.ParameterType))) {
                    Add(call.Name switch {
                        "Sin"=>Op.Sin,"Cos"=>Op.Cos,"Tan"=>Op.Tan,"Atan2"=>Op.Atan2,"Abs"=>Op.Abs,"Sign"=>Op.Sign,
                        "Max"=>Op.Max,"Min"=>Op.Min,"Pow"=>Op.Pow,"Sqrt"=>Op.Sqrt,"Exp"=>Op.Exp,"Round"=>Op.Round,
                        "Floor"=>Op.Floor,"Ceil"=>Op.Ceil,"Clamp"=>Op.Clamp,"Clamp01"=>Op.Clamp01,
                        "Lerp"=>Op.Lerp,"LerpUnclamped"=>Op.LerpRaw,"MoveTowards"=>Op.Approach,
                        _=>throw Error("Unsupported Mathf call "+call.Name)
                    });
                } else if(type=="UnityEngine.Time") {
                    Add(call.Name switch {"get_time"=>Op.Time,"get_deltaTime"=>Op.Delta,_=>throw Error("Unsupported clock.")});
                } else if(type=="UnityEngine.Input" && call.Parameters.Count==1 &&
                    call.Parameters[0].ParameterType.FullName=="UnityEngine.KeyCode" && ops.Count>0 && ops[^1].op==Op.Const &&
                    ins.Previous.OpCode.Name.StartsWith("ldc.i4") && int.TryParse(ops[^1].data,out int key) && key>=97 && key<=122) {
                    ops.RemoveAt(ops.Count-1);
                    indices[ins]=ops.Count;
                    Add(call.Name switch {"GetKey"=>Op.Key,"GetKeyDown"=>Op.Pressed,"GetKeyUp"=>Op.Released,_=>throw Error("Invalid key read.")},key);
                } else throw Error("Unavailable call "+type+"."+call.Name+". Only numeric helpers and supported Unity math, time or letter keys.");
            }
            else if(name is "nop" or "conv.r4") continue;
            else if(name=="conv.i4") Add(Op.Int);
            else if(name=="cgt.un") Add(Op.Cgt);
            else if(name=="clt.un") Add(Op.Clt);
            else if(name is "ret" or "pop" or "dup" or "ceq" or "cgt" or "clt" or "add" or "sub" or "mul" or "div" or "rem" or "neg" or "and" or "or" or "xor")
                Add(Enum.Parse<Op>(name,true));
            else throw Error("Unsupported operation "+name+". Simplify the expression.");
        }
        return fn.Parameters.Count+" "+fn.Body.Variables.Count+" "+string.Join(" ",ops.Select(o=>o.op+":"+(o.branch==null?o.data:indices[o.branch].ToString())));
    }

    static void ProbeWorld(GameCode code,params (Target t,GameCode code)[] linked)
    {
        // A placement script can legitimately require a floor hit or an unobstructed view.
        foreach(var view in new[]{"wall","floor","sky"}) {
            if(ProbeView(code,view,linked)) return;
        }
        throw Error("No objects appeared in wall, floor or sky tests. Use an immediate spawn or a clear trigger.");
    }

    sealed class ProbeScene(GameCode code) : ModApi.Scene
    {
        public int count,frame;
        readonly bool[] live=new bool[64];
        public Number Invoke(Effect op,Number[] a) {
            if(op==Effect.Create) {
                live[ModApi.Index(a[0],64)]=true;
                var request=new ObjectRequest(a[1],a[2],a[3],a[4],a[5],code.Recipes);
                if(request.position.Length>75) throw Error("Spawn within 75 metres of the player.");
                count++;
            }
            if(op==Effect.Destroy) live[ModApi.Index(a[0],64)]=false;
            if(op==Effect.Jump || op==Effect.MouseDown) return frame%20==3;
            if(op==Effect.MouseUp) return frame%20==13;
            if(op==Effect.Touching || op==Effect.Sprint || op==Effect.Mouse) return frame%20>=3 && frame%20<13;
            if(op==Effect.PropCount) return 7;
            if(op==Effect.RayId) return 64;
            if(op==Effect.Position || op==Effect.RayPoint) return new Number(1,1,3);
            if(op==Effect.GetScale || op==Effect.GetColor) return new Number(1,1,1);
            if(op==Effect.Exists) return a[0].x>=64?a[0].x<71:a[0].x>=0 && live[ModApi.Index(a[0],64)];
            if(op==Effect.IsCrate || op==Effect.Ground || op==Effect.GetGravity || op==Effect.GetMass) return 1;
            if(ModApi.Types[(int)op][0]=='v') return new Number(0,0,0);
            return 0;
        }
    }
    static bool ProbeView(GameCode? code,string view,(Target t,GameCode code)[] linked)
    {
        var scene=code==null?null:new ProbeScene(code);
        var api=new ModApi {World=scene!};
        var vm=code==null?null:new GameCode.Instance(code,api);
        var siblings=linked.SelectMany(x=>Enumerable.Range(0,x.t.Id=="PropMotion.Acceleration"?7:1)
            .Select(i=>(target:x.t,vm:new GameCode.Instance(x.code,api),fields:new Number[x.code.BaseFields],index:i))).ToArray();
        Number[] args={new Number(0,0,0),new Number(0,1.62f,0),new Number(0,0,1),new Number(1,0,0),
            new Number(0,0,1),new Number(0,1.62f,12),new Number(0,0,-1),false,true,1f/60};
        if(view=="floor") {
            args[4]=new Number(0,-.6f,.8f);
            args[5]=new Number(0,0,2.16f);
            args[6]=new Number(0,1,0);
        } else if(view=="sky") {
            args[4]=new Number(0,.6f,.8f);
            args[5]=new Number(0,37.62f,48);
            args[6]=new Number(0,0,0);
        }
        int count=0;
        var letters=linked.SelectMany(x=>x.code.Uses).Concat(code?.Uses??Array.Empty<string>()).Distinct().Where(x=>x.StartsWith("key.")).Select(x=>(int)x[^1]).ToArray();
        for(int frame=0;frame<120;frame++) {
            int phase=frame%20;
            int trigger=frame/20;
            int selected=trigger<letters.Length?letters[trigger]:-1;
            args[7]=selected<0 && phase==3;
            args[8]=frame%60<35;
            if(scene!=null) scene.frame=frame;
            bool Key(int key,Op op)=>(key==selected || (selected<0 && trigger>=4)) &&
                (op==Op.Key?phase>=3 && phase<13:op==Op.Pressed?phase==3:phase==13);
            var velocity=new Number(0,0,6);
            var wall=frame<40?new Number(-1,0,0):frame<80?new Number(1,0,0):new Number(0,0,0);
            foreach(var peer in siblings) {
                var values=peer.target.Method.ParameterList.Parameters.Select(p=>
                    p.Identifier.Text switch {
                        "grounded"=>args[8],"jump"=>(Number)(phase==3),"isCrate"=>(Number)(peer.index<6),
                        "sprint"=>(Number)(phase>10),"dt"=>args[9],"position"=>args[0],"aim"=>args[4],
                        "forward"=>args[2],"aimPoint"=>args[5],"right"=>args[3],"wallNormal"=>wall,"velocity"=>velocity,
                        _=>p.Type!.ToString()=="Vector3"?new Number(0,0,1):new Number(0)
                    }).ToArray();
                var result=peer.vm.Run(values,peer.fields,frame/60f,1f/60,Key);
                if(peer.target.Id=="PlayerMotion.Velocity") velocity=result;
            }
            if(vm==null) continue;
            vm.Run(args,Array.Empty<Number>(),frame/60f,1f/60,Key);
            foreach(var command in vm.Batch.Items) {
                if(command.position.Length>75) throw Error("Spawn within 75 metres of the player.");
                count++;
            }
        }
        return code==null || code.Recipes.Length==0 || count+scene!.count>0;
    }

    static void Probe(GameCode code, Target t)
    {
        if(code.IsAddition) { ProbeWorld(code); return; }
        var vm=new GameCode.Instance(code);
        var fields=new Number[code.BaseFields];
        var args=new Number[code.Arguments];
        for(int frame=0;frame<120;frame++) {
            for(int i=0;i<args.Length;i++) {
                var p=t.Method.ParameterList.Parameters[i];
                args[i]=p.Type!.ToString() switch {
                    "Vector3"=>frame%4==0?new Number(0,0,0):new Number(i+1,0,2),
                    "bool"=>((frame>>(i%5))&1)!=0,
                    _=>1f/60
                };
            }
            vm.Run(args,fields,frame/60f,1f/60,(key,op)=>frame%3==1);
        }
    }
}

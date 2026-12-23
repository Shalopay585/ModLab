using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Never load an author assembly. Roslyn receives source strings, no projects,
// analyzers, generators, response files or user-specified references.
var output=Path.Combine(Environment.GetEnvironmentVariable("MODLAB_SCRATCH")??throw new InvalidOperationException(),"answer.json");
object answer;
try {
    var refs=Directory.EnumerateFiles("refs","*.dll").Select(p=>MetadataReference.CreateFromFile(Path.GetFullPath(p))).ToArray();
    if(args is ["--stage"]) {
        // The guard owns the parent directory. Neither source parsing nor
        // compilation can start until the complete reviewed request appears.
        var idle=System.Diagnostics.Stopwatch.StartNew();
        while(!File.Exists("input.json")) {
            if(idle.Elapsed.TotalSeconds>120) return;
            Thread.Sleep(25);
        }
    }
    var input=File.ReadAllText("input.json");
    var digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    using var document=JsonDocument.Parse(input);
    var rootInput=document.RootElement;
    bool artJob=rootInput.ValueKind==JsonValueKind.Object;
    var files=(artJob?rootInput.GetProperty("files"):rootInput).Deserialize<string[]>();
    // Collect independent failures in one isolated pass, without exposing partial output.
    var failures=new List<string>();
    byte[] Shader(string slot,Func<byte[]> compile) {
        try {return compile();}
        catch(InvalidDataException error) {
            failures.Add(slot+": "+error.Message[..Math.Min(320,error.Message.Length)]);
            return [];
        }
    }
    var shaders=artJob ? rootInput.GetProperty("art").EnumerateArray()
        .Select((m,i)=>Shader($"shader{i}",()=>PixelCompiler.Compile(m.GetProperty("shader").GetString(),i))).ToArray() : Array.Empty<byte[]>();
    var viewShaders=artJob && rootInput.TryGetProperty("views",out var views)
        ? views.EnumerateArray().Select((view,i)=>Shader($"view{i}",()=>PixelCompiler.View(view.GetProperty("pixel").GetString(),
            view.GetProperty("medium").GetString(),view.GetProperty("field").GetString(),view.GetProperty("trace").GetBoolean(),
            view.GetProperty("size").Deserialize<int[]>(),view.TryGetProperty("phases",out var phases)?phases.GetInt32():1,
            view.TryGetProperty("bounces",out var bounces)?bounces.GetInt32():0,
            view.TryGetProperty("extended",out var extended) && extended.GetBoolean(),i))).ToArray() : Array.Empty<byte[]>();
    if(shaders.Concat(viewShaders).Sum(blob=>(long)blob.Length)>10*1024*1024)
        throw new InvalidDataException("Combined shader programs exceed compiler output memory.");
    var trees=files.Select((s,i)=>CSharpSyntaxTree.ParseText(s,new CSharpParseOptions(LanguageVersion.CSharp9),$"Script{i+1}.cs")).ToArray();
    foreach(var tree in trees) {
        var root=tree.GetRoot();
        if(root.ContainsDirectives || root.DescendantNodes().Any(n=>n is DestructorDeclarationSyntax or PointerTypeSyntax or FunctionPointerTypeSyntax ||
           n is AttributeListSyntax {Target.Identifier.ValueText:"assembly" or "module"}))
            throw new InvalidDataException("Use ordinary managed player scripts without directives or interop.");
    }
    var options=new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,optimizationLevel:OptimizationLevel.Release,
        allowUnsafe:false,deterministic:true,concurrentBuild:false);
    var compilation=CSharpCompilation.Create("Mod_"+digest,trees,refs,options);
    using var buffer=new MemoryStream();
    var result=compilation.Emit(buffer);
    if(!result.Success || failures.Count!=0) {
        var errors=result.Diagnostics.Where(d=>d.Severity==DiagnosticSeverity.Error).Take(9).Select(d=>d.ToString());
        throw new InvalidDataException(string.Join("\n",failures.Take(4).Concat(errors)));
    }
    if(buffer.Length>147456) throw new InvalidDataException(
        $"Compiled assembly is {buffer.Length} bytes, {buffer.Length-147456} over the 144 KiB limit. "+
        "Consolidate repeated code and embedded data. Leave headroom for later edits.");
    buffer.Position=0;
    using var module=ModuleDefinition.ReadModule(buffer);
    var entry=module.GetType("ModEntry");
    if(entry==null || !entry.IsPublic || entry.IsAbstract || entry.HasGenericParameters ||
        entry.BaseType?.FullName!="ModLab.GameMod" || entry.BaseType.Scope.Name!="Assembly-CSharp")
        throw new InvalidDataException("Provide public class ModEntry : ModLab.GameMod in the global namespace.");
    Policy.Inspect(module);
    if(artJob && rootInput.TryGetProperty("models",out var models)) {
        var declared=models.EnumerateArray().Select(o=>o.GetProperty("id").GetString()).ToHashSet();
        var used=new HashSet<string>();
        foreach(var method in module.GetTypes().SelectMany(t=>t.Methods).Where(m=>m.HasBody))
            foreach(var ins in method.Body.Instructions)
                if(ins.Operand is MethodReference call && call.DeclaringType.FullName=="ModLab.GameMod" && call.Name=="Model") {
                    if(ins.Previous?.OpCode.Code!=Code.Ldstr || ins.Previous.Operand is not string id)
                        throw new InvalidDataException("Call Model with a literal asset id during Install.");
                    used.Add(id);
                }
        if(!used.SetEquals(declared))
            throw new InvalidDataException("Call Model with each declared model id. Check capitalization and remove unused requests.");
    }
    var overrides=entry.Methods.Where(m=>m.IsVirtual && !m.IsNewSlot && m.Name.Contains('_')).Select(m=>m.Name.Replace('_','.')).ToArray();
    // Derive actual script references across all types including nested helpers.
    var reads=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach(var t in module.GetTypeReferences().Where(t=>t.Scope.Name=="Assembly-CSharp"))
        reads.Add(t.Name+".cs");
    foreach(var m in module.GetMemberReferences().Where(m=>m.DeclaringType.Scope?.Name=="Assembly-CSharp")) {
        if(m.Name=="EnableRealtimeGI") overrides=overrides.Append("lighting.gi").ToArray();
        if(m.Name=="get_ScenePipeline") overrides=overrides.Append("graphics.pipeline").ToArray();
        if(m.Name=="RegisterSpell") reads.Add("Spellbook.cs");
        if(m.Name=="RegisterHud") reads.Add("GameplayHud.cs");
        if(m.Name is "get_Player" or "get_View") reads.Add("LabPlayer.cs");
        if(m.Name=="get_Level") reads.Add("scene.playground");
        if(m.DeclaringType.FullName=="ModLab.GameMod" && !m.Name.StartsWith("get_") && m.Name.Contains('_'))
            reads.Add(m.Name[..m.Name.IndexOf('_')]+".cs");
    }
    if(shaders.Length!=0 && !module.GetMemberReferences().Any(m=>m.Name=="Finish" && m.DeclaringType.FullName=="ModLab.GameMod"))
        throw new InvalidDataException("Use Finish(index) to apply your generated material.");
    var optionsUsed=new HashSet<string>();
    foreach(var method in module.GetTypes().SelectMany(t=>t.Methods).Where(m=>m.HasBody))
        foreach(var ins in method.Body.Instructions) {
            if(ins.Operand is not MethodReference call || call.DeclaringType.FullName!="ModLab.GameMod" ||
               call.Name is not ("Tune" or "Switch" or "Choice" or "Tint" or "Pressed" or "Held")) continue;
            if(ins.Previous?.OpCode.Code!=Code.Ldstr)throw new InvalidDataException("Pass a literal descriptor to "+call.Name);
            optionsUsed.Add((call.Name is "Pressed" or "Held"?"Binding":call.Name)+"|"+ins.Previous.Operand);
        }
    var settings=optionsUsed.Order().ToArray();
    try { ModLab.Option.Parse(settings); }
    catch(InvalidDataException) {
        // Locate invalid literals only on failure. Keep the emitted IL authoritative.
        foreach(var setting in settings) {
            try { ModLab.Option.Parse([setting]); }
            catch(InvalidDataException error) {
                int split=setting.IndexOf('|');
                var literal=setting[(split+1)..];
                string help=setting[..split]=="Choice"
                    ?" Choice format is id|label|default|first|second. Include the default among the options. For key bindings use Pressed or Held instead."
                    :"";
                foreach(var tree in trees)
                    foreach(var node in tree.GetRoot().DescendantNodes().OfType<LiteralExpressionSyntax>())
                        if(node.Token.ValueText==literal) {
                            var pos=node.GetLocation().GetLineSpan().StartLinePosition;
                            throw new InvalidDataException($"{tree.FilePath}({pos.Line+1},{pos.Character+1}): {error.Message}{help}");
                        }
                throw;
            }
        }
        throw;
    }
    answer=new {digest,bytes=buffer.ToArray(),overrides,reads,shaders,viewShaders,settings};
} catch(InvalidDataException e) {
    answer=new {error=e.Message[..Math.Min(2200,e.Message.Length)]};
} catch(Exception e) {
    answer=new {error="Compiler failed: "+e.GetType().Name+" "+e.Message[..Math.Min(300,e.Message.Length)]};
}
File.WriteAllText(output,JsonSerializer.Serialize(answer));

static class Policy
{
    // Defense in depth. The OS boundary and separate supervisor stay mandatory.
    static readonly string[] denied={
        "System.IO.","System.Net.","System.Reflection.","System.Runtime.InteropServices.","System.Runtime.Loader.",
        "System.Runtime.Remoting.","System.Runtime.Serialization.","System.Security.","System.Threading.",
        "System.Diagnostics.Process","System.Diagnostics.EventLog","System.Diagnostics.Trace","System.Management.",
        "System.CodeDom.","System.Configuration.","Microsoft.Win32.","Microsoft.CSharp.","System.AppDomain",
        "System.Environment","System.Console","System.Activator","System.GC",
        "System.Runtime.CompilerServices.Unsafe","System.Runtime.CompilerServices.ModuleInitializer",
        "UnityEngine.Networking.","UnityEngine.Windows.","UnityEngine.PlayerPrefs","UnityEngine.Caching",
        "UnityEngine.AssetBundle","UnityEngine.Microphone","UnityEngine.WebCam","UnityEngine.WWW",
        "UnityEngine.LowLevel.","UnityEngine.CrashReport","UnityEngine.Diagnostics.","UnityEngine.Profiling.",
        "UnityEngine.SceneManagement.SceneManager","UnityEngine.SceneManagement.SceneManagerAPI",
        "UnityEngine.InputSystem.LowLevel.","UnityEngine.InputSystem.InputSystem","Unity.Collections.LowLevel.Unsafe.",
        "Unity.Jobs.","Unity.Burst.","UnityEngine.AddressableAssets.","UnityEngine.ResourceManagement."
    };

    // Game presentation and input belong to the player. Keep OS-facing operations separate.
    static bool ExternalOrProtected(string owner,string member) => owner switch {
        "UnityEngine.GUIUtility" => member is "get_systemCopyBuffer" or "set_systemCopyBuffer",
        "UnityEngine.Screen" => member is "MoveMainWindowTo" or "set_brightness" or "set_sleepTimeout",
        "UnityEngine.ScreenCapture" => member is not ("CaptureScreenshotAsTexture" or "CaptureScreenshotIntoRenderTexture"),
        "UnityEngine.Application" => member is not ("get_isFocused" or "get_isPlaying" or "get_targetFrameRate" or
            "set_targetFrameRate" or "get_systemLanguage" or "get_platform" or "get_version" or "get_unityVersion"),
        "System.Delegate" => member is not ("Combine" or "Remove" or "op_Equality" or "op_Inequality"),
        _ => false
    };

    public static void Inspect(ModuleDefinition module) {
        if(module.ModuleReferences.Count!=0 || module.Resources.Count!=0)
            throw new InvalidDataException("Native libraries and embedded resources are unavailable.");
        foreach(var t in module.GetTypeReferences()) {
            if(t.Scope.Name=="Assembly-CSharp" && t.FullName!="ModLab.GameMod" &&
                t.FullName!="ModLab.LevelItem" && !t.FullName.StartsWith("ModLab.Gameplay.",StringComparison.Ordinal))
                throw new InvalidDataException("Protected game system "+t.Name);
            if(denied.Any(prefix=>t.FullName.StartsWith(prefix,StringComparison.Ordinal)))
                throw new InvalidDataException("Unavailable outside gameplay: "+t.FullName);
        }
        foreach(var m in module.GetMemberReferences()) {
            string owner=m.DeclaringType.FullName;
            if(ExternalOrProtected(owner,m.Name) ||
                (owner=="System.Type" && m.Name is not ("GetTypeFromHandle" or "op_Equality" or "op_Inequality")) ||
                m.Name is "GetType" or "MemberwiseClone" or "DontDestroyOnLoad" or "DestroyImmediate" or
                    "SendMessage" or "BroadcastMessage" or "SendMessageUpwards" or "IssuePluginEvent" or "IssuePluginEventAndData" or
                    "CreateExternalTexture" or "UpdateExternalTexture" or "LoadRawTextureData" or "get_escapeKey" ||
                (owner=="UnityEngine.Time" && m.Name.StartsWith("set_",StringComparison.Ordinal)) ||
                (owner=="UnityEngine.Resources" && m.Name.StartsWith("Unload",StringComparison.Ordinal)) ||
                (m is MethodReference method && method.Parameters.Any(p=>p.ParameterType.IsPointer)))
                throw new InvalidDataException("Protected operation: "+m.FullName);
        }
        foreach(var type in module.GetTypes()) foreach(var m in type.Methods) {
            if(m.IsPInvokeImpl || m.IsInternalCall || m.IsNative || m.Name=="Finalize" ||
               (type.Name=="<Module>" && m.Name==".cctor") ||
               (m.HasBody && m.Body.Instructions.Any(i=>i.OpCode==OpCodes.Calli || i.OpCode==OpCodes.Localloc)))
                throw new InvalidDataException("Only managed gameplay code is supported.");
        }
    }
}

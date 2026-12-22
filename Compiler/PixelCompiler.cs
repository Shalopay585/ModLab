using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

internal static partial class PixelCompiler
{
    [DllImport("d3dcompiler_47.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int D3DCompile(byte[] source,nuint size,string name,IntPtr defines,IntPtr include,
        string entry,string target,uint flags,uint effect,out IntPtr code,out IntPtr errors);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr Address(IntPtr blob);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate nuint Size(IntPtr blob);
    static byte[] Read(IntPtr blob,int limit) {
        IntPtr methods=Marshal.ReadIntPtr(blob);
        int count=checked((int)Marshal.GetDelegateForFunctionPointer<Size>(Marshal.ReadIntPtr(methods,4*IntPtr.Size))(blob));
        if(count>limit) throw new InvalidDataException("Reduce pixel shader complexity.");
        var bytes=new byte[count];
        Marshal.Copy(Marshal.GetDelegateForFunctionPointer<Address>(Marshal.ReadIntPtr(methods,3*IntPtr.Size))(blob),bytes,0,count);
        return bytes;
    }
    // Called only by the LPAC compiler. No includes, user-defined bindings, new
    // entry points, unbounded loops, or access to output bindings. The player never compiles source.
    static readonly Regex Counted=new(@"\bfor\s*\(\s*int\s+([a-zA-Z_]\w*)\s*=\s*0\s*;\s*\1\s*<\s*([1-9][0-9]{0,2})\s*;\s*(?:\1\s*\+\+|\+\+\s*\1)\s*\)\s*\{");
    static string Validate(string body,string part,int firstLine=1,bool stream=false) {
        if(body==null || body.Length>32768)
            throw new InvalidDataException($"{part}({firstLine},1): Supply an HLSL body of at most 32768 characters.");
        InvalidDataException At(int offset,string reason) {
            int line=firstLine,column=1;
            for(int i=0;i<offset;i++) {
                if(body[i]=='\n') {line++;column=1;}
                else column++;
            }
            return new InvalidDataException($"{part}({line},{column}): {reason}");
        }
        // XOR is integer math. Only the clip intrinsic discards pixels.
        var bad=Regex.Match(body,@"[^A-Za-z0-9_ \r\n\t.+*/%(),;?:<>=!&|^{}\-]|//|/\*|\*/|\b(?i:clip(?=\s*\()|modLabCounter\w*|do|while|switch|asm|register|groupshared|auxOutput|extraOutput|mistOutput|detailOutput|driftOutput|reductions|accumulator|volumeOutput|volumeInput|discard|return|cbuffer|struct|typedef|static|extern|class|interface|globallycoherent|(?:RW|RasterizerOrdered|Texture|Sampler|Buffer|Interlocked|SV_)\w*)\b",
            RegexOptions.CultureInvariant);
        if(bad.Success) {
            if(bad.Length==1) throw At(bad.Index,$"Unsupported HLSL character U+{(int)bad.Value[0]:X4}. Use plain body syntax without directives or arrays.");
            if(bad.Value.Contains('/')) throw At(bad.Index,"Remove HLSL comments.");
            if(bad.Value.Equals("clip",StringComparison.OrdinalIgnoreCase) || bad.Value.Equals("discard",StringComparison.OrdinalIgnoreCase))
                throw At(bad.Index,"Pixel discard is forbidden. Replace clip() or discard with conditional output.");
            throw At(bad.Index,$"Forbidden HLSL token '{bad.Value[..Math.Min(48,bad.Length)]}'. Use local math, supplied helpers and bounded for loops.");
        }
        int depth=0,statements=0;
        for(int i=0;i<body.Length;i++) {
            char c=body[i];
            if(c=='{') depth++;
            if(c=='}') depth--;
            if(depth<0 || depth>8) throw At(i,"Unmatched brace or HLSL nesting deeper than 8.");
            if(c==';' && ++statements>1024) throw At(i,"Limit each HLSL body to 1024 statements.");
        }
        if(depth!=0) throw At(body.Length,"Missing closing HLSL brace.");
        // Require a literal bound and a braced body. Use a private counter and
        // a read-only local index so a mutation or inout call cannot extend it.
        var loops=Counted.Matches(body);
        var starts=loops.Select(m=>m.Index).ToHashSet();
        foreach(Match keyword in Regex.Matches(body,@"\bfor\b",RegexOptions.IgnoreCase))
            if(!starts.Contains(keyword.Index)) throw At(keyword.Index,"Use for(int i=0;i<8;i++){ ... } with a constant bound.");
        int total=0,after=0,nestedEnd=0,outer=0;
        foreach(Match loop in loops) {
            int trips=int.Parse(loop.Groups[2].Value);
            bool nested=loop.Index<after;
            total+=nested ? trips*outer : trips;
            if((nested && (!stream || loop.Index<nestedEnd)) || total>(stream?2048:256))
                throw At(loop.Index,stream?"Use at most two nested loops and 2048 total trips per stream kernel.":"Use non-nested loops with at most 256 total iterations per body.");
            if(!nested) outer=trips;
            int outerEnd=after;
            int start=loop.Index+loop.Length;
            depth=1;after=start;
            while(after<body.Length && depth!=0) {
                char c=body[after++];
                if(c=='{') depth++;
                if(c=='}') depth--;
            }
            if(nested){ nestedEnd=after;after=outerEnd; }
            var heavy=Regex.Match(body[start..after],@"\b(March|Trace|Reflection|Clouds|CloudLight|SunVisibility|RtxSurface|RtxIntegrate)\s*\(");
            if(heavy.Success) throw At(start+heavy.Index,"Keep heavy ray and cloud queries outside authored loops.");
        }
        return Counted.Replace(body,m=>{
            var counter="modLabCounter"+m.Index;
            return "[loop] for(int "+counter+"=0;"+counter+"<"+m.Groups[2].Value+
                ";++"+counter+"){const int "+m.Groups[1].Value+"="+counter+";"+new string('\n',m.Value.Count(c=>c=='\n'));
        });
    }
    static string Insert(string body,string part,int firstLine=1,bool stream=false)=>
        $"\n#line {firstLine} \"{part}\"\n"+Validate(body,part,firstLine,stream)+"\n";
    internal static byte[] Compile(string body,int index=0) {
        return ProgramBytes(File.ReadAllText("Surface.hlsl").Replace("// AUTHOR_BODY",Insert(body,$"shader{index}")),1048576);
    }
    internal static byte[] View(string body,string medium,string field,bool trace,int[] size,int phases=1,int bounces=0,bool extended=false,int index=0) {
        if(field.StartsWith("rtxpt 2\n",StringComparison.Ordinal) || field.StartsWith("rtxpt 2\r\n",StringComparison.Ordinal)){
            if(!extended || trace || bounces!=0 || medium!="" || phases!=2 ||
               size is not [2048,64,>=1 and <=64] || !Regex.IsMatch(body,@"\bField\s*\(") ||
               !Regex.IsMatch(body,@"\blayer\b"))
                throw new InvalidDataException("RTXPT scene requires an extended Field view with size [2048,64,1..64], phases=2, no trace, hardware bounces or medium.");
            return ScenePacket(body,field,index);
        }
        if(field.StartsWith("gpu 1\n",StringComparison.Ordinal) || field.StartsWith("gpu 1\r\n",StringComparison.Ordinal)) {
            if(!extended || phases<2 || phases>128 || size is not {Length:3} || size.Any(n=>n<1 || n>2048) ||
               (long)size[0]*size[1]*size[2]>8388608 || bounces!=0 || medium!="" || body!="graph")
                throw new InvalidDataException("Use pixel graph, empty medium, extended, 2..128 phases and up to 8 Mi cells without hardware path bounces.");
            return GraphPacket(field,phases,index);
        }
        bool stream=field.StartsWith("stream ",StringComparison.Ordinal);
        string pixelSource=Insert(body,$"pixel{index}"),mediumSource=Insert(medium,$"medium{index}");
        bool rtx=field.StartsWith("rtxpt 1\n",StringComparison.Ordinal) || field.StartsWith("rtxpt 1\r\n",StringComparison.Ordinal);
        if(rtx && (!extended || trace || bounces!=0 || medium!=""))
            throw new InvalidDataException("Use an extended analytic RTXPT field with trace=false, bounces=0 and empty medium.");
        string helpers="";
        string fieldSource=stream?"":rtx?RtxField(field,index,out helpers):Insert(field,$"field{index}");
        if(stream && !extended) throw new InvalidDataException("Streams require extended=true.");
        if(size is not {Length:3} || size.Any(n=>n<1 || n>2048)) throw new InvalidDataException("Invalid 3D field size.");
        bool volume=!string.IsNullOrWhiteSpace(field);
        if(extended && (phases<2 || (long)size[0]*size[1]*size[2]>8388608))
            throw new InvalidDataException("Extended fields need multiple phases and at most 8 Mi cells.");
        if(phases<0 || phases>128 || phases>1 && (!volume || (long)size[0]*size[1]*size[2]>33554432))
            throw new InvalidDataException("Multi-pass fields need a kernel, 2..128 phases and up to 32M voxels.");
        if(phases<=1 && Regex.IsMatch(body+medium+field,@"\b(Scatter|Gather|LoadAux|LoadExtra|PreviousAux|PreviousExtra|FieldAux|FieldExtra)\b"))
            throw new InvalidDataException("Shared fields need phases >= 2.");
        if(bounces<0 || bounces>8 || bounces>0 && !trace || bounces==0 && Regex.IsMatch(body+medium,@"\bHardwarePath\b"))
            throw new InvalidDataException("HardwarePath requires trace and 1..8 bounces.");
        if(volume!=Regex.IsMatch(body+" "+medium,@"\bField(?:Aux|Extra)?\s*\("))
            throw new InvalidDataException("Supply field only when sampling it with Field(uvw).");
        if(Regex.IsMatch(field,@"\b(Generate|priorField|sceneTex|tree|raysTex|Scene|World|Normal|RayData)\b"))
            throw new InvalidDataException("Use uvw, noise and frame constants only in field.");
        if(string.IsNullOrWhiteSpace(body) || !Regex.IsMatch(body,@"\blayer\b"))
            throw new InvalidDataException("Assign layer in the view shader.");
        if(!trace && Regex.IsMatch(body+" "+medium,@"\b(Trace|SunVisibility|Reflection|NodeData|tree)\b"))
            throw new InvalidDataException("Enable trace for geometry queries.");
        if(Regex.IsMatch(medium,@"\b(March|Medium|Clouds|Reflection|Trace)\b") ||
            Regex.Matches(body,@"\b(Trace|Reflection|March|Clouds|CloudLight|SunVisibility)\s*\(").Count>32 ||
            Regex.Matches(medium,@"\b(?:CloudLight|SunVisibility)\s*\(").Count>1)
            throw new InvalidDataException("Reduce nested ray queries. Use one CloudLight or SunVisibility per medium sample.");
        string template=(extended?"#define EXTENDED_FIELD\n":"")+File.ReadAllText("View.hlsl");
        if(stream) template="#define STREAM_VIEW\n"+template;
        string source=template
            .Replace("// VOLUME_BODY",mediumSource)
            .Replace("// PIXEL_BODY",pixelSource);
        var pixel=ProgramBytes(source,1048576);
        if(!volume) return pixel;
        if(stream) return StreamPacket(pixel,field,template,phases,index);
        if(rtx) template=template.Replace("void Generate(",helpers+"\nvoid Generate(");
        string grid=extended?"":$"#define FIELD_SIZE uint3({size[0]},{size[1]},{size[2]})\n";
        string kernel=(phases>1?"#define MULTI_FIELD\n":"")+"#define VOLUME_KERNEL\n"+grid+template
            .Replace("// FIELD_BODY",fieldSource);
        var compute=ProgramBytes(kernel,1048576-pixel.Length,"cs_5_0");
        // Each DXBC header contains the exact byte length of its own program.
        return [..pixel,..compute];
    }
    static byte[] ProgramBytes(string program,int limit,string target="ps_5_0") {
        var source=Encoding.ASCII.GetBytes(program);
        int result=D3DCompile(source,(nuint)source.Length,"Material",IntPtr.Zero,IntPtr.Zero,"main",target,1u<<11,0,out var code,out var errors);
        try {
            if(result<0 || code==IntPtr.Zero) {
                string message=errors==IntPtr.Zero?"Compilation failed":Encoding.ASCII.GetString(Read(errors,32768)).TrimEnd('\0');
                throw new InvalidDataException("HLSL: "+message);
            }
            return Read(code,limit);
        } finally {
            if(code!=IntPtr.Zero) Marshal.Release(code);
            if(errors!=IntPtr.Zero) Marshal.Release(errors);
        }
    }
}

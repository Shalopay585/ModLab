using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

internal static partial class PixelCompiler
{
    [DllImport("SceneDXC.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory|DllImportSearchPath.System32)]
    static extern int CompileScene(byte[] text,int size,[Out]byte[] output,int capacity,[Out]byte[] message,int length);

    // Only signed packets cross the wire. No mod controls a binding or compiler option.
    static byte[] ScenePacket(string body,string field,int index) {
        InvalidDataException Error(int line,string message)=>new($"field{index}({line},1): {message}");
        if(field.Length>32768)throw Error(1,"Scene exceeds 32768 characters.");
        var lines=field.Replace("\r\n","\n").Split('\n');
        int surface=Array.IndexOf(lines,"surface"), lights=Array.FindIndex(lines,l=>l.StartsWith("lights ",StringComparison.Ordinal));
        if(surface is <2 or >65 || lights<=surface+1 || lights>=lines.Length-1 ||
            !int.TryParse(lines[lights].AsSpan(7),out int count) || count is <1 or >32)
            throw Error(1,"Use 1..64 shapes, surface, material body, lights N (1..32), light body.");
        var shapes=new List<float>();
        int spheres=0;
        for(int i=1;i<surface;i++){
            var args=lines[i].Split(' ',StringSplitOptions.RemoveEmptyEntries);
            int kind=args.Length switch {8 when args[0]=="box"=>1,6 when args[0]=="sphere"=>2,7 when args[0]=="cylinder"=>3,_=>0};
            if(kind==0 || !int.TryParse(args[1],out int tag) || tag is <1 or >65535)
                throw Error(i+1,"Use box id minXYZ maxXYZ, sphere id centerXYZ radius or cylinder id bottomXYZ radius height.");
            float[] f=new float[6];
            for(int j=2;j<args.Length;j++)
                if(!float.TryParse(args[j],NumberStyles.Float,CultureInfo.InvariantCulture,out f[j-2]) || !(Math.Abs(f[j-2])<=4096))
                    throw Error(i+1,"Coordinates must be finite and within 4096.");
            if(kind==1?(f[3]<=f[0] || f[4]<=f[1] || f[5]<=f[2]):(f[3]<=0 || (kind==3 && f[4]<=0) || (kind==2 && ++spheres>12)))
                throw Error(i+1,"Use positive shape dimensions and at most twelve spheres.");
            shapes.AddRange([f[0],f[1],f[2],kind,f[3],f[4],f[5],tag]);
        }
        string Callback(int a,int b) {
            string s=string.Join('\n',lines[a..b]);
            if(string.IsNullOrWhiteSpace(s) || Regex.IsMatch(s,@"\b(?:for|[Rr]tx\w*|Sharc\w*|HashGrid\w*|NEEAT\w*|[Mm]l\w*|[Rr]ayQuery|[Ww]ave\w*|\w*MemoryBarrier\w*|Group\w*|[Aa]llMemory\w*)\b",RegexOptions.NonBacktracking))
                throw Error(a+1,"Only flat material or emitter math is allowed.");
            return Insert(s,$"field{index}",a+1);
        }
        string material=Callback(surface+1,lights),emitter=Callback(lights+1,lines.Length);
        string ps="#define EXTENDED_FIELD\n"+File.ReadAllText("View.hlsl").Replace("// VOLUME_BODY","").Replace("// PIXEL_BODY",Insert(body,$"pixel{index}"));
        byte[] pixel=ProgramBytes(ps,1048576);
        var intro=File.ReadAllLines("RTXPT_Intro.hlsli");
        var pt=File.ReadAllLines("Sdk/PathTracer/PathTracer.hlsli");
        string code=Regex.Replace(File.ReadAllText("RtxScene.hlsl"),@"// (INTRO|RTXPT) (\d+)-(\d+)",m=>{
            var file=m.Groups[1].Value=="INTRO"?intro:pt;
            return string.Join('\n',file[(int.Parse(m.Groups[2].Value)-1)..int.Parse(m.Groups[3].Value)]);
        }).Replace("Luminance(path.GetThp())","mlLuma(throughput)").Replace("path.getVertexIndex()","vertex")
          .Replace("Bridge::getMaxBounceLimit()","limit").Replace("// MATERIAL",material).Replace("// EMITTER",emitter);
        var input=Encoding.UTF8.GetBytes(code);
        var errors=new byte[8192];
        var shader=new byte[1048576];
        int n=CompileScene(input,input.Length,shader,shader.Length,errors,errors.Length);
        if(n<=0)throw new InvalidDataException($"HLSL: DXC ({n}) "+Encoding.UTF8.GetString(errors).TrimEnd('\0'));
        using var result=new MemoryStream();
        using var w=new BinaryWriter(result);
        w.Write(pixel);w.Write(0x32585452);w.Write(surface-1);w.Write(count);w.Write(n);
        foreach(float v in shapes)w.Write(v);
        w.Write(shader,0,n);
        if(result.Length>1048576)throw Error(1,"RTXPT packet exceeds 1 MiB.");
        return result.ToArray();
    }
}

using System.Text;
using System.Text.RegularExpressions;

internal static partial class PixelCompiler
{
    // GPU1. Only the broker compiles DXBC. No includes, native pointers, external
    // resources, shader caches or application-owned targets in the author input.
    static byte[] GraphPacket(string text,int phases,int index) {
        if(text.Length>196608 || text.Any(c=>c>126 || (c<32 && c!='\n' && c!='\r' && c!='\t')) ||
           Regex.IsMatch(text,@"(?m)^\s*#\s*(?!define\b|if\b|elif\b|else\b|endif\b|undef\b|ifdef\b|ifndef\b)\S"))
            throw new InvalidDataException("Use local ASCII HLSL up to 192 KiB. Only macros and conditional directives are supported.");
        var sections=new Dictionary<string,string>();
        var lines=text.Replace("\r","").Split('\n');
        int line=1;
        InvalidDataException Bad(string s)=>new($"field{index}({line},1): {s}");
        bool Name(string s)=>Regex.IsMatch(s,@"^[A-Za-z][A-Za-z0-9_]{0,47}$");
        uint Num(string s,uint max)=>uint.TryParse(s,out uint n) && n>0 && n<=max?n:throw Bad("Invalid positive number "+s);
        uint Dim(string s) {
            var part=s.Split('/');
            int tag=Array.IndexOf(new[]{"","N","W","H"},part[0]);
            if(tag<1 || part.Length>2)return Num(s,16777215);
            return ((uint)tag<<24)|(part.Length==1?1:Num(part[1],16777215));
        }
        var ids=new Dictionary<string,uint>{{"scene",64},{"rays",65},{"tree",66},{"stats",67},{"out",68}};
        var resources=new List<uint[]>();
        var commands=new List<(int line,string[] tokens)>();
        int pos=1;
        for(;pos<lines.Length && !lines[pos].StartsWith('@');pos++) {
            line=pos+1;
            string[] t=lines[pos].Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
            if(t.Length==0)continue;
            int type=Array.IndexOf(new[]{"buffer","append","counter","texture","volume"},t[0]);
            if(type<0) {commands.Add((line,t));continue;}
            if(resources.Count>=64 || t.Length!=(type<3?4:type+2) || !Name(t[1]) || !ids.TryAdd(t[1],(uint)resources.Count))
                throw Bad("Bad resource declaration or duplicate ID.");
            uint stride=type<3?Num(t[2],2048):t[2] switch {"r"=>1u,"rg"=>2u,"rgba"=>3u,"r16"=>4u,"rg16"=>5u,"rgba16"=>6u,_=>0u};
            if(stride==0 || (type<3 && stride%4!=0))throw Bad("Invalid format or stride.");
            resources.Add([ (uint)type,stride,Dim(t[3]),type<3?1:Dim(t[4]),type!=4?1:Dim(t[5]) ]);
        }
        while(pos<lines.Length) {
            line=pos+1;
            var section=lines[pos++][1..].Trim();
            int start=pos;
            while(pos<lines.Length && !lines[pos].StartsWith('@'))pos++;
            if(!Name(section) || !sections.TryAdd(section,$"\n#line {start+1} \"field{index}\"\n"+string.Join('\n',lines[start..pos])+"\n"))
                throw Bad("Invalid or repeated @section.");
        }
        if(commands.Count<1 || commands.Count>128)throw Bad("Use 1..128 commands.");
        var frame=File.ReadAllText("View.hlsl");
        frame="#define EXTENDED_FIELD\n"+frame[frame.IndexOf("SamplerState linearClamp",StringComparison.Ordinal)..frame.IndexOf("float3 Scene(",StringComparison.Ordinal)];
        var shared=frame+sections.GetValueOrDefault("shared","");
        using var output=new MemoryStream();
        using var writer=new BinaryWriter(output);
        writer.Write(ProgramBytes("float4 main():SV_Target{return 0;}",1048576));
        writer.Write(0x31555047);
        writer.Write(resources.Count);writer.Write(commands.Count);
        foreach(var r in resources) foreach(var v in r)writer.Write(v);
        uint Id(string n)=>ids.TryGetValue(n,out uint value)?value:throw Bad("Unknown resource "+n);
        uint[] List(string n)=>n=="-"?[]:n.Split(',').Select(Id).ToArray();
        byte[] Shader(string name,string profile) {
            if(!sections.TryGetValue(name,out var src))throw Bad("Missing shader @"+name);
            return ProgramBytes(shared+src,1048576,profile+"_5_0");
        }
        int ticks=0;bool presented=false;
        foreach(var cmd in commands) {
            line=cmd.line;
            var t=cmd.tokens;
            if(t.Length<3)throw Bad("Missing command arguments.");
            uint stage=t[0] switch {"init"=>0u,"tick"=>1u,"frame"=>2u,_=>throw Bad("Expected init, tick or frame.")};
            uint op=t[1] switch {"cs"=>0u,"draw"=>1u,"clear"=>2u,"swap"=>3u,"count"=>4u,_=>throw Bad("Unknown operation.")};
            int required=op<2?8:4;
            if(t.Length<required)throw Bad("Incomplete "+t[1]);
            uint x=1,y=1,z=1,mode=0,arg=uint.MaxValue,condition=0;
            foreach(string flag in t[required..]) {
                if(flag.StartsWith("if=") && int.TryParse(flag[3..],out int slot) && slot>=0 && slot<64)condition=(uint)slot+1;
                else if(flag.StartsWith("indirect=") && op<2) {
                    arg=Id(flag[9..]);
                    if(arg>=64 || resources[(int)arg][0]!=0 || resources[(int)arg][1]!=4)throw Bad("Indirect count requires a uint buffer.");
                } else throw Bad("Unknown flag "+flag);
            }
            uint[] read=op<2?List(t[6]):[],write=op<2?List(t[7]):[Id(t[2])];
            if(read.Length>16 || read.Any(v=>v>66) || write.Length>8 || write.Length==0 ||
                write.Distinct().Count()!=write.Length || read.Intersect(write).Any() || write.Contains(arg))
                throw Bad("Invalid binding count or read/write alias.");
            if(stage==1)ticks++;
            if(op==0) {
                x=Dim(t[3]);y=Dim(t[4]);z=Dim(t[5]);
                if(write.Any(v=>v>=64 && v!=67))throw Bad("Compute writes only private UAVs or stats.");
            } else if(op==1) {
                x=Dim(t[4]);y=Dim(t[5]);
                mode=t[3] switch {"replace"=>0u,"add"=>1u,"min"=>2u,"max"=>3u,"alpha"=>4u,_=>throw Bad("Unknown blend.")};
                if(write.Any(v=>v!=68 && (v>=64 || resources[(int)v][0]!=3)))throw Bad("Draw to private 2D textures or out.");
                if(write.Contains(68u)) {
                    if(stage!=2 || mode!=0 || condition!=0 || presented)throw Bad("Present once with frame draw replace.");
                    presented=true;
                }
            } else {
                if(write[0]>=64)throw Bad("Private resources only.");
                var a=resources[(int)write[0]];
                if(op==2) {
                    if(!float.TryParse(t[3],System.Globalization.CultureInfo.InvariantCulture,out var f) || !float.IsFinite(f) || (a[0]<3 && f!=0))
                        throw Bad("Clear buffers to zero or textures to finite values.");
                    mode=BitConverter.SingleToUInt32Bits(f);
                } else {
                    uint other=Id(t[3]);
                    if(other>=64 || other==write[0])throw Bad("Choose two private resources.");
                    var b=resources[(int)other];
                    if(op==3?!a.SequenceEqual(b):!(a[0] is 1 or 2 && b[0]==0 && b[1]==4))throw Bad("Incompatible swap or count.");
                    write=[write[0],other];
                }
            }
            foreach(var v in new[]{stage,op,x,y,z,mode,arg,condition,(uint)read.Length,(uint)write.Length})writer.Write(v);
            foreach(var v in read.Concat(write))writer.Write(v);
            if(op<2) {
                foreach(string profile in op==0?new[]{"cs"}:new[]{"vs","ps"}) {
                    var blob=Shader(t[2]+(op==0?"":"_"+profile),profile);
                    writer.Write(blob.Length);writer.Write(blob);
                }
            }
            if(output.Length>1048576)throw Bad("Combined shader packet exceeds 1 MiB.");
        }
        if(!presented || ticks>phases)throw Bad("Need a final presentation and enough phases for each tick.");
        return output.ToArray();
    }
}

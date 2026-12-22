using System.Text;
using System.Text.RegularExpressions;

internal static partial class PixelCompiler
{
    // The entire stream description is covered by review and the existing signed view payload.
    // Keep the pixel DXBC first so earlier players reject the unknown compute suffix.
    static byte[] StreamPacket(byte[] pixel,string field,string template,int phases,int index) {
        string[] parts=Regex.Split(field.Replace("\r",""),@"(?m)^kernel ");
        var header=Regex.Match(parts[0],@"\Astream ([0-9]{1,7}) ([0-9]{1,6}) ([0-9]{1,7})\s*\z");
        if(!header.Success || parts.Length<2 || parts.Length>33)
            throw new InvalidDataException("Use stream items bins sprites then 1–32 kernel sections.");
        int n=int.Parse(header.Groups[1].Value), bins=int.Parse(header.Groups[2].Value), sprites=int.Parse(header.Groups[3].Value);
        if(n<1 || n>2097152 || bins<1 || bins>262144 || sprites>1048576)
            throw new InvalidDataException("Stream capacity exceeded (2097152 items, 262144 bins, 1048576 sprites).");
        var prefix=template[..template.IndexOf("#ifdef VOLUME_KERNEL",StringComparison.Ordinal)];
        var lib=File.ReadAllText("Stream.hlsl");
        string source=prefix+$"\n#define CAP {n}u\n#define BINS {bins}u\n#define SPRITES {sprites}u\n";
        using var output=new MemoryStream();
        using var writer=new BinaryWriter(output);
        writer.Write(pixel);writer.Write(0x31525453);writer.Write(n);writer.Write(bins);writer.Write(sprites);
        void Emit(int mode,string code,string profile="cs_5_0"){
            var bytes=ProgramBytes(source+code,1048576-(int)output.Length-4,profile);
            writer.Write(mode);writer.Write(bytes);
        }
        bool repeating=false,loopDone=false,sorted=false,ending=false;
        int cost=0,headerLine=1+parts[0].Count(c=>c=='\n');
        foreach(string section in parts.Skip(1)) {
            int firstLine=headerLine+1;
            headerLine+=section.Count(c=>c=='\n');
            int line=section.IndexOf('\n');
            string stage=(line<0?section:section[..line]).Trim();
            string body=line<0?"":section[(line+1)..];
            if(stage=="sort"){
                if(sorted || repeating || ending || !string.IsNullOrWhiteSpace(body))
                    throw new InvalidDataException("Use one empty kernel sort before iteration.");
                sorted=true;
                for(int i=1;i<=3;i++) Emit(4+i,$"#define SCAN {i}\n"+lib);
                cost+=3;
                continue;
            }
            int mode=stage switch {
                "items"=>1,"bins"=>2,"cells"=>3,"once"=>4,
                "iterate"=>8,"repeat"=>9,"finish"=>10,"volume"=>11,
                _=>throw new InvalidDataException("Unknown stream kernel. Use items/bins/cells/once/iterate/repeat/finish/volume.")
            };
            if(ending && mode<10 || mode==8 && (repeating || loopDone) || mode==9 && !repeating ||
                repeating && mode>=10) throw new InvalidDataException("Pair iterate and repeat, then put finish/volume last.");
            if(mode==8) repeating=true;
            if(mode==9){repeating=false;loopDone=true;}
            ending|=mode>=10;
            if(string.IsNullOrWhiteSpace(body) || Regex.IsMatch(body,@"\b(stream\w*|storage|reductions|dispatchIndex|main|EmitVertex|modLabCounter\w*)\b",RegexOptions.IgnoreCase))
                throw new InvalidDataException("Use only public stream helpers and a nonempty kernel body.");
            var safe=Insert(body,$"field{index}",firstLine,true);
            Emit(mode,$"#define MODE {mode}\n"+lib.Replace("// STREAM_BODY",safe));
            cost++;
        }
        if(repeating || cost>phases) throw new InvalidDataException("Check stream iteration pairs and signed phase budget.");
        if(sprites>0) {
            Emit(12,"#define MAKE_ARGS\n"+lib);
            Emit(13,"#define SPRITE_VERTEX\n"+lib,"vs_5_0");
            Emit(14,"#define SPRITE_PIXEL\n"+lib,"ps_5_0");
        }
        return output.ToArray();
    }
}

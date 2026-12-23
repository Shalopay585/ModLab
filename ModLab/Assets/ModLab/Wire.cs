using System;
using System.IO;
using System.Text;

namespace ModLab
{
    // One writer per direction. Publish a positive sequence last. Never deserialize
    // a player string, length, path or action in the manager.
    [Serializable] internal sealed class RevisionFrame { public string json=null; public byte[] program=null; }
    internal enum Operation { Pause=1, Resume, Activate, Disable }
    internal enum Result { None, Ready, Done, Rejected, Fault }
    // A reviewed literal is signed with the revision. Only validated data crosses back on Resume.
    [Serializable] internal sealed class Tuning { public Adjustment[] changes=Array.Empty<Adjustment>(); }
    [Serializable] internal sealed class Adjustment { public string family="", id="", value=""; }
    internal sealed class Option
    {
        static readonly System.Globalization.CultureInfo Culture=System.Globalization.CultureInfo.InvariantCulture;
        public readonly string Kind,Id,Label,Default,Unit,Literal;
        public readonly float Min,Max;
        public readonly string[] Choices;
        public static readonly string[] Keys="A B C D E F G H I J K L M N O P Q R S T U V W X Y Z Space Tab Enter LeftShift LeftCtrl RightShift RightCtrl UpArrow DownArrow LeftArrow RightArrow Digit0 Digit1 Digit2 Digit3 Digit4 Digit5 Digit6 Digit7 Digit8 Digit9 MouseLeft MouseRight MouseMiddle MouseBack MouseForward".Split(' ');
        static bool Number(string s,out float n)=>float.TryParse(s,System.Globalization.NumberStyles.Float,Culture,out n) && n>=-1000000 && n<=1000000;
        public bool Valid(string value) {
            if(string.IsNullOrEmpty(value) || value.Length>48)return false;
            switch(Kind) {
                case "Tune": return Number(value,out var n) && n>=Min && n<=Max;
                case "Switch": return value=="0" || value=="1";
                case "Tint": return value.Length==6 && Array.TrueForAll(value.ToCharArray(),Uri.IsHexDigit);
                case "Choice": return Array.IndexOf(Choices,value)>=0;
                case "Binding": return Array.IndexOf(Keys,value)>=0;
                default:return false;
            }
        }
        Option(string raw) {
            if(raw==null || raw.Length>256 || Array.Exists(raw.ToCharArray(),char.IsControl))throw new InvalidDataException("Invalid setting text.");
            var p=raw.Split('|');
            if(p.Length<4 || p[1].Length<1 || p[1].Length>32 || Array.Exists(p[1].ToCharArray(),c=>!char.IsLetterOrDigit(c) && c!='_') ||
               string.IsNullOrWhiteSpace(p[2]) || p[2].Length>48)throw new InvalidDataException("Use a short setting ID and label.");
            Kind=p[0]; Id=p[1]; Label=p[2]; Default=p[3]; Literal=raw.Substring(Kind.Length+1);
            if(Kind=="Tune") {
                if(p.Length<6 || p.Length>7 || !Number(p[4],out Min) || !Number(p[5],out Max) || Min>=Max)
                    throw new InvalidDataException("Expected Tune id|label|default|min|max|unit.");
                Unit=p.Length==7?p[6]:"";
            } else if(Kind=="Choice") {
                Choices=new string[p.Length-4];
                Array.Copy(p,4,Choices,0,Choices.Length);
                if(Choices.Length<2 || Choices.Length>16 || Array.Exists(Choices,s=>string.IsNullOrWhiteSpace(s) || s.Length>48))
                    throw new InvalidDataException("Provide 2 to 16 short choices.");
            } else if(p.Length!=4)throw new InvalidDataException("Expected id|label|default.");
            if(!Valid(Default))throw new InvalidDataException("Invalid or reserved "+Kind+" default for "+Id);
        }
        internal static Option[] Parse(string[] raw) {
            if(raw==null)return Array.Empty<Option>();
            if(raw.Length>32)throw new InvalidDataException("Limit each mod to 32 settings.");
            var ids=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result=Array.ConvertAll(raw,s=>new Option(s));
            foreach(var o in result) if(!ids.Add(o.Id))throw new InvalidDataException("Conflicting setting ID "+o.Id);
            return result;
        }
    }
    internal static class Wire
    {
        const int Magic=0x33304c4d;
        public const int ReplySize=16;
        public const int MaxManifest=32768, MaxProgram=256*1024*1024, MaxBatch=384*1024*1024;
        // Keep large, already encoded graphics payloads out of a second JSON/base64 layer.
        public static byte[] Batch(RevisionFrame[] items) {
            using var stream=new MemoryStream();
            using var writer=new BinaryWriter(stream,Encoding.UTF8,true);
            if(items.Length<1) throw new InvalidDataException("Invalid active set.");
            writer.Write(items.Length);
            foreach(var item in items) {
                var json=Encoding.UTF8.GetBytes(item.json);
                if(json.Length>MaxManifest || item.program.Length>MaxProgram ||
                    stream.Length+8+json.Length+item.program.Length>MaxBatch)
                    throw new InvalidDataException("This scene exceeds the 192 MiB active package budget.");
                writer.Write(json.Length); writer.Write(json);
                writer.Write(item.program.Length); writer.Write(item.program);
            }
            return stream.ToArray();
        }
        public static RevisionFrame[] Unpack(byte[] bytes) {
            using var stream=new MemoryStream(bytes,false);
            using var reader=new BinaryReader(stream);
            byte[] Part(int limit) {
                int length=reader.ReadInt32();
                if(length<=0 || length>limit || length>stream.Length-stream.Position) throw new InvalidDataException();
                return reader.ReadBytes(length);
            }
            int count=reader.ReadInt32();
            if(count<1 || count>(bytes.Length-4)/10) throw new InvalidDataException();
            var items=new RevisionFrame[count];
            for(int i=0;i<count;i++) items[i]=new RevisionFrame {
                json=Encoding.UTF8.GetString(Part(MaxManifest)),program=Part(MaxProgram)
            };
            if(stream.Position!=bytes.Length) throw new InvalidDataException();
            return items;
        }
        public static void Send(Stream file,int sequence,Operation op,string manifest="",byte[] program=null)
        {
            byte[] data=Encoding.UTF8.GetBytes(manifest);
            program=program??Array.Empty<byte>();
            if(sequence<=0 || data.Length>MaxManifest || program.Length>MaxBatch ||
               (op==Operation.Activate ? data.Length==0 || program.Length==0 : op==Operation.Resume ? data.Length!=0 || program.Length>1048576 : data.Length+program.Length!=0))
                throw new InvalidDataException("Invalid supervisor command.");
            using var w=new BinaryWriter(file,Encoding.UTF8,true);
            file.Position=0;
            w.Write(0); w.Flush();
            w.Write(Magic); w.Write((int)op); w.Write(data.Length); w.Write(program.Length);
            w.Write(data); w.Write(program);
            file.SetLength(file.Position);
            w.Flush();
            file.Position=0; w.Write(sequence); w.Flush();
        }
        public static Operation Read(Stream file,int previous,out string manifest,out byte[] program)
        {
            manifest=null; program=null;
            file.Position=0;
            using var r=new BinaryReader(file,Encoding.UTF8,true);
            int sequence=r.ReadInt32();
            if(sequence==0 || sequence==previous) return 0;
            if(sequence!=previous+1 || r.ReadInt32()!=Magic) throw new InvalidDataException();
            var op=(Operation)r.ReadInt32();
            int m=r.ReadInt32(), p=r.ReadInt32();
            if(op<Operation.Pause || op>Operation.Disable || m<0 || p<0 || m>MaxManifest || p>MaxBatch ||
                (op==Operation.Activate ? m==0 || p==0 : op==Operation.Resume ? m!=0 || p>1048576 : m+p!=0)) throw new InvalidDataException();
            manifest=Encoding.UTF8.GetString(r.ReadBytes(m)); program=r.ReadBytes(p);
            if(file.Position!=20+m+p) throw new InvalidDataException();
            return op;
        }
        public static byte[] Reply(int sequence,Result result)
        {
            var bytes=new byte[ReplySize];
            BitConverter.GetBytes(Magic).CopyTo(bytes,0);
            BitConverter.GetBytes(sequence).CopyTo(bytes,4);
            BitConverter.GetBytes((int)result).CopyTo(bytes,8);
            BitConverter.GetBytes(~(Magic^sequence^(int)result)).CopyTo(bytes,12);
            return bytes;
        }
        public static Result Parse(byte[] bytes,int sequence,bool pending)
        {
            if(bytes.Length!=ReplySize || BitConverter.ToInt32(bytes,0)!=Magic ||
                BitConverter.ToInt32(bytes,4)!=sequence) return Result.None;
            int code=BitConverter.ToInt32(bytes,8);
            if(BitConverter.ToInt32(bytes,12)!=~(Magic^sequence^code)) return Result.None;
            if(sequence==0) return pending && code==1 ? Result.Ready : Result.None;
            if(!pending) return code==4 ? Result.Fault : Result.None;
            return code==2 || code==3 ? (Result)code : Result.None;
        }
    }
}

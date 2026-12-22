using System;
using System.IO;
using System.Text;

namespace ModLab
{
    // One writer per direction. Publish a positive sequence last. Never deserialize
    // a player string, length, path or action in the manager.
    [Serializable] internal sealed class RevisionFrame { public string json; public byte[] program; }
    internal enum Operation { Pause=1, Resume, Activate, Disable }
    internal enum Result { None, Ready, Done, Rejected, Fault }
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
               (op==Operation.Activate ? data.Length==0 || program.Length==0 : data.Length+program.Length!=0))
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
                (op==Operation.Activate ? m==0 || p==0 : m+p!=0)) throw new InvalidDataException();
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

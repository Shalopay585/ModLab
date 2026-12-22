using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

// Only the local Windows account can decrypt these per-installation files.
// No HTTP handler can read or write them. The control pipe never returns a secret.
static class PrivateKeys
{
    [StructLayout(LayoutKind.Sequential)]
    struct Blob {public int Length;public IntPtr Data;}
    [DllImport("crypt32.dll",SetLastError=true)]
    static extern bool CryptProtectData(ref Blob data,IntPtr description,ref Blob entropy,IntPtr reserved,IntPtr prompt,int flags,out Blob result);
    [DllImport("crypt32.dll",SetLastError=true)]
    static extern bool CryptUnprotectData(ref Blob data,IntPtr description,ref Blob entropy,IntPtr reserved,IntPtr prompt,int flags,out Blob result);
    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr memory);
    static readonly HashSet<string> unreadable=new();
    static string Root=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
    static string FileFor(string provider)=>Path.Combine(Root,"private",provider switch {
        "openai"=>"openai.dpapi","anthropic"=>"anthropic.dpapi",_=>throw new InvalidDataException()});
    static byte[] Transform(byte[] data,string provider,bool protect) {
        var salt=SHA256.HashData(Encoding.UTF8.GetBytes("ModLab/"+provider+"/"+Convert.ToHexString(File.ReadAllBytes(Path.Combine(Root,"publisher.der")))));
        using var input=new Pinned(data);
        using var entropy=new Pinned(salt);
        Blob output;
        const int noUI=1;
        bool ok=protect?CryptProtectData(ref input.Value,IntPtr.Zero,ref entropy.Value,IntPtr.Zero,IntPtr.Zero,noUI,out output)
                       :CryptUnprotectData(ref input.Value,IntPtr.Zero,ref entropy.Value,IntPtr.Zero,IntPtr.Zero,noUI,out output);
        if(!ok)throw new CryptographicException();
        try {
            var copy=new byte[output.Length];
            Marshal.Copy(output.Data,copy,0,copy.Length);
            return copy;
        } finally {
            Marshal.Copy(new byte[output.Length],0,output.Data,output.Length);
            LocalFree(output.Data);
        }
    }
    sealed class Pinned : IDisposable {
        GCHandle handle;
        public Blob Value;
        public Pinned(byte[] bytes) {
            handle=GCHandle.Alloc(bytes,GCHandleType.Pinned);
            Value=new Blob{Length=bytes.Length,Data=handle.AddrOfPinnedObject()};
        }
        public void Dispose()=>handle.Free();
    }
    public static void Load() {
        foreach(var provider in new[]{"openai","anthropic"}) {
            var file=new FileInfo(FileFor(provider));
            if(!file.Exists) continue;
            try {
                if(file.Length>8192 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
                var data=Transform(File.ReadAllBytes(file.FullName),provider,false);
                try {Providers.SetKey(provider,Encoding.UTF8.GetString(data));}
                finally {CryptographicOperations.ZeroMemory(data);}
            } catch(Exception) {unreadable.Add(provider);}
        }
    }
    public static string Status(string provider)=>unreadable.Contains(provider)?"locked":
        File.Exists(FileFor(provider))?"saved":Providers.KeyStatus(provider)=="set"?"environment":"empty";
    public static void Save(string provider,string value) {
        var file=FileFor(provider);
        if(value.Length==0) File.Delete(file);
        else {
            var bytes=Encoding.UTF8.GetBytes(value);
            var tmp=file+"."+Guid.NewGuid().ToString("N");
            try {
                File.WriteAllBytes(tmp,Transform(bytes,provider,true));
                File.Move(tmp,file,true);
            } finally {CryptographicOperations.ZeroMemory(bytes);File.Delete(tmp);}
        }
        unreadable.Remove(provider);
        Providers.SetKey(provider,value.Length==0?null:value);
    }
}

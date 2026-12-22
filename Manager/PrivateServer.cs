#if MODLAB_VERSIONED
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ModLab;

// Only the protected supervisor owns this process and its anonymous control pipe.
internal sealed class PrivateServer : IDisposable
{
    static string Preference=>Path.Combine(Host.Root,"server-folder");
#if MODLAB_CHECK_LOCAL
    internal PrivateServer(string path) {Folder=LocalFolder(path);}
#endif
    public string Folder {get;private set;}
    public string Adapter="loopback-test";
    public string Address {get;private set;}
    public string Status {get;private set;}="Stopped";
    public string PairCode,PairAddress;
    public string[] Devices {get;private set;}=[];
    public string OpenAI="empty",Anthropic="empty";
    public bool Active {get;private set;}
    public bool Ready=>Active && Address!=null && !stopping;
    public bool Shared=>Ready && Adapter!="loopback-test";
    public event Action Changed,KeysChanged;
    Process broker;
    bool stopping,disposed;
    readonly CancellationTokenSource lifetime=new();

    public PrivateServer() {
        try {
            if(File.Exists(Preference)) Folder=LocalFolder(File.ReadAllText(Preference));
        } catch(Exception){Status="Choose the extracted server folder again.";}
    }
    static string LocalFolder(string path) {
        if(!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
           new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("Choose a local server folder on a fixed drive.");
        var dir=new DirectoryInfo(path);
        for(var check=dir;check!=null;check=check.Parent)
            if(!check.Exists || check.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Choose an extracted server without linked folders.");
        return dir.FullName;
    }
    public void Select(string folder) {
        if(Active) return;
        var path=LocalFolder(folder);
        if(!File.Exists(Path.Combine(path,"server.sig")) && Directory.Exists(Path.Combine(path,"ModLab-Server")))
            path=LocalFolder(Path.Combine(path,"ModLab-Server"));
        if(!File.Exists(Path.Combine(path,"server.sig")))
            throw new InvalidDataException($"Choose the extracted ModLab-Server v{LocalProof.Release} folder.");
        Directory.CreateDirectory(Host.Root);
        Library.Write(Preference,path);
        Folder=path;
        Status="Ready to start";
    }
    static byte[] Read(string path,int max) {
        var file=new FileInfo(path);
        if(!file.Exists || file.Length>max || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Missing or invalid server files. Extract a clean copy.");
        return File.ReadAllBytes(file.FullName);
    }
    internal static void Verify(string folder,CancellationToken ct) {
        var root=LocalFolder(folder);
        var bytes=Read(Path.Combine(root,"server.json"),512*1024);
        using var stream=typeof(PrivateServer).Assembly.GetManifestResourceStream("Publisher");
        using var key=new MemoryStream();
        stream.CopyTo(key);
        using var rsa=RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(key.ToArray(),out _);
        if(!rsa.VerifyData(bytes,Read(Path.Combine(root,"server.sig"),1024),HashAlgorithmName.SHA256,RSASignaturePadding.Pss))
            throw new InvalidDataException("Untrusted server. Extract the server from the same release as this client.");
        using var doc=JsonDocument.Parse(bytes);
        if(doc.RootElement.GetProperty("format").GetString()!="ModLab private server 1" ||
           doc.RootElement.GetProperty("release").GetString()!=LocalProof.Release)
            throw new InvalidDataException($"This client needs ModLab Server v{LocalProof.Release}.");
        var expected=doc.RootElement.GetProperty("files").Deserialize<Dictionary<string,string>>();
        void Check(DirectoryInfo dir) {
            foreach(var file in dir.EnumerateFileSystemInfos()) {
                ct.ThrowIfCancellationRequested();
                string name=Path.GetRelativePath(root,file.FullName).Replace('\\','/');
                if(file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("Linked files are not supported.");
                if(file is DirectoryInfo sub) {
                    if(name is "private" or "Data" or "artifacts") continue;
                    Check(sub);
                } else {
                    if(name is "server.json" or "server.sig" or "publisher.der" or "Host/author/cli.txt" or
                        "Host/author/claude.txt" or "Host/author/blender.txt" or "Host/author/modules.zip") continue;
                    if(!expected.Remove(name,out var digest)) {
                        if(name.StartsWith("Host/") || name.StartsWith("runtime/") || name.StartsWith("Tools/"))
                            throw new InvalidDataException("Unexpected files in the server. Extract a clean copy.");
                        continue;
                    }
                    using var source=File.OpenRead(file.FullName);
                    if(Convert.ToHexString(SHA256.HashData(source))!=digest)
                        throw new InvalidDataException("Server files changed. Extract a clean copy.");
                }
            }
        }
        Check(new DirectoryInfo(root));
        if(expected.Count!=0) throw new InvalidDataException("Incomplete server folder. Extract the entire ZIP.");
    }
    public static string Find(string name) {
        if(name=="codex")return CodexCli.FindInstalled();
        foreach(var item in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')) {
            var dir=item.Trim(' ','"');
            if(Path.IsPathFullyQualified(dir) && !dir.StartsWith(@"\\") && File.Exists(Path.Combine(dir,name+".exe")))
                return Path.Combine(dir,name+".exe");
        }
        return null;
    }
    ProcessStartInfo Command(string path,params string[] args) {
        var info=new ProcessStartInfo(path) {UseShellExecute=false,CreateNoWindow=true,
            WorkingDirectory=Folder,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false)};
        foreach(var arg in args)info.ArgumentList.Add(arg);
        foreach(var name in info.Environment.Keys.ToArray())
            if(name.StartsWith("DOTNET_",StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("CORECLR_",StringComparison.OrdinalIgnoreCase))info.Environment.Remove(name);
        return info;
    }
    void Show(string status) {Status=status;if(!disposed)Changed?.Invoke();}
    public async Task Run(Func<Task> connect) {
        if(Active || Folder==null || disposed)return;
        Active=true;
        stopping=false;
        var result="Server stopped unexpectedly. Check the adapter and whether another server is running.";
        try {
            Show("Checking server files…");
            var token=lifetime.Token;
            await Task.Run(()=>Verify(Folder,token),token);
            token.ThrowIfCancellationRequested();
            if(System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Any(x=>x.Port==48740 || Adapter!="loopback-test" && x.Port==48738))
                throw new InvalidDataException("Another server is using the port. Stop it first.");
            Show("Preparing the server and modeling tools…");
            var prep=Command(Path.Combine(Folder,"runtime","dotnet.exe"),Path.Combine(Folder,"Host","ModHost.dll"),"--prepare");
            prep.Environment.Remove("OPENAI_API_KEY");
            prep.Environment.Remove("ANTHROPIC_API_KEY");
            prep.Environment["GIT_TERMINAL_PROMPT"]="0";
            using(var setup=Process.Start(prep)) {
                setup.StandardInput.Close();
                var drain=Task.WhenAll(setup.StandardError.BaseStream.CopyToAsync(Stream.Null),setup.StandardOutput.BaseStream.CopyToAsync(Stream.Null));
                await setup.WaitForExitAsync(token);
                await drain;
                if(setup.ExitCode!=0)throw new InvalidDataException("Setup failed. Check private NTFS folder access and the original server identity. Start-Server.cmd shows details.");
            }
            token.ThrowIfCancellationRequested();
            Show("Starting private server…");
            var start=Command(Path.Combine(Folder,"runtime","dotnet.exe"),Path.Combine(Folder,"Host","ModHost.dll"),"--managed",Adapter);
            start.WorkingDirectory=Path.Combine(Folder,"Host");
            broker=Process.Start(start);
            _=broker.StandardError.BaseStream.CopyToAsync(Stream.Null);
            while(await broker.StandardOutput.ReadLineAsync() is string line) {
                if(disposed || stopping || !line.StartsWith("MODLAB ",StringComparison.Ordinal))continue;
                var parts=line[7..].Split(' ',StringSplitOptions.RemoveEmptyEntries);
                if(parts is ["ready",var address]) {
                    Address=address;
                    Show("Running");
                    if(Shared) Send("devices");
                    await connect();
                } else if(parts is ["keys",var open,var claude]) {
                    OpenAI=open;Anthropic=claude;
                    Show("Running");
                    KeysChanged?.Invoke();
                } else if(parts is ["save-failed"]) Show("Could not update the saved key. Check your Windows account and folder access.");
                else if(parts is ["busy"]) Show("Finish active jobs before changing keys.");
                else if(parts is ["pair",var ip,var code] && code.Length==10 && code.All(Uri.IsHexDigit) && System.Net.IPAddress.TryParse(ip,out _)) {
                    PairCode=code;PairAddress=ip;Changed?.Invoke();
                } else if(parts is ["pair-end"]) {
                    PairCode=null;Send("devices");Changed?.Invoke();
                }
                else if(parts is ["devices",..]) {
                    Devices=parts.Skip(1).Where(x=>Guid.TryParseExact(x,"N",out _)).ToArray();
                    Changed?.Invoke();
                }
            }
            await broker.WaitForExitAsync();
            if(stopping) result="Stopped";
        } catch(InvalidDataException e){result=e.Message;}
          catch(OperationCanceledException){result="Stopped";}
          catch(Exception){result="Could not start or connect. Check the folder, permissions and port.";}
        finally {
            ClosePipe();
            broker?.Dispose();broker=null;
            OpenAI=Anthropic="empty";Active=false;
            Devices=[];Address=PairCode=null;
            Show(result);
        }
    }
    public void Send(string command) {
        if(!Ready) return;
        try {broker.StandardInput.WriteLine(command);broker.StandardInput.Flush();}
        catch(IOException){Show("Control channel closed. Waiting for server exit.");}
    }
    public void Stop() {
        if(!Ready) return;
        Send("stop");stopping=true;
        Show("Finishing accepted jobs before shutdown…");
    }
    void ClosePipe(){try{broker?.StandardInput.Close();}catch(IOException){}}
    public void Dispose() {
        disposed=true;lifetime.Cancel();
        ClosePipe();
    }
}
#endif

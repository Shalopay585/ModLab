using System.Diagnostics;
using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.RegularExpressions;

static class Portable
{
    static readonly string Host=AppContext.BaseDirectory;
    static readonly string Home=Path.GetFullPath(Path.Combine(Host,".."));
    static readonly string AuthorDir=Path.Combine(Host,"author");
    static readonly object Gate=new();

    static string? Find(string name) => (Environment.GetEnvironmentVariable("PATH")??"").Split(';')
        .Select(p=>p.Trim(' ','"')).Where(p=>Path.IsPathFullyQualified(p) && !p.StartsWith(@"\\"))
        .Select(p=>Path.Combine(p,name+".exe")).FirstOrDefault(File.Exists);

    public static string? Discover() {
        var custom=Environment.GetEnvironmentVariable("MODLAB_BLENDER");
        if(!string.IsNullOrWhiteSpace(custom)) return custom;
        var baseDir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Blender Foundation");
        return Find("blender") ?? (Directory.Exists(baseDir)?Directory.GetDirectories(baseDir,"Blender 5*")
            .OrderDescending().Select(d=>Path.Combine(d,"blender.exe")).FirstOrDefault(File.Exists):null)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam","steamapps","common","Blender","blender.exe");
    }

    public static void Prepare() {
        if(!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(Host,"portable"))) throw new InvalidOperationException();
        using var identity=WindowsIdentity.GetCurrent();
        foreach(string name in new[]{"private","Data"}) {
            var dir=new DirectoryInfo(Path.Combine(Home,name));
            if(!dir.Exists) {
                var acl=new DirectorySecurity();
                acl.SetAccessRuleProtection(true,false);
                acl.AddAccessRule(new FileSystemAccessRule(identity.User!,FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
                dir.Create(acl);
            }
            dir.Refresh();
            if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint) || !dir.GetAccessControl().AreAccessRulesProtected)
                throw new InvalidDataException("Use a private NTFS directory for "+name);
        }
        using var setup=File.Open(Path.Combine(Home,"private","setup.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var owner=Path.Combine(Home,"private","owner.key");
        var secret=Path.Combine(Home,"private","publisher.pk8");
        var pub=Path.Combine(Home,"publisher.der");
        using var rsa=RSA.Create(3072);
        if(File.Exists(secret)) rsa.ImportPkcs8PrivateKey(File.ReadAllBytes(secret),out _);
        else {
            if(File.Exists(pub) || Directory.Exists(Path.Combine(Home,"Data","state")))
                throw new InvalidDataException("Restore the original private directory.");
            File.WriteAllBytes(secret,rsa.ExportPkcs8PrivateKey());
        }
        if(!File.Exists(owner)) File.WriteAllBytes(owner,RandomNumberGenerator.GetBytes(32));
        File.WriteAllBytes(pub,rsa.ExportSubjectPublicKeyInfo());
        foreach(var app in new[]{"codex","claude"}) {
            var file=Path.Combine(AuthorDir,(app=="codex"?"cli":app)+".txt");
            var exe=app=="codex"?CodexCli.FindInstalled():Find(app);
            if(exe!=null) File.WriteAllText(file,exe);
            else File.Delete(file);
        }
    }

    // Fetch the same immutable trees as Stage-ModelLibraries. Never install into Blender or run package installers.
    public static void Libraries(string destination) {
        lock(Gate) {
            if(File.Exists(destination)) return;
            var git=Find("git")??throw new InvalidDataException("Git unavailable for first model setup.");
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var dir=Directory.CreateTempSubdirectory("ModLabForge");
            try {
                void Run(params string[] args) {
                    var info=new ProcessStartInfo(git){WorkingDirectory=dir.FullName,UseShellExecute=false,CreateNoWindow=true,
                        RedirectStandardError=true,RedirectStandardOutput=true,RedirectStandardInput=true};
                    info.Environment["GIT_TERMINAL_PROMPT"]="0";
                    info.Environment["GCM_INTERACTIVE"]="never";
                    foreach(var key in new[]{"OPENAI_API_KEY","ANTHROPIC_API_KEY","GIT_ASKPASS","SSH_ASKPASS"}) info.Environment.Remove(key);
                    foreach(var arg in args) info.ArgumentList.Add(arg);
                    using var proc=Process.Start(info)!;
                    proc.StandardInput.Close();
                    var io=Task.WhenAll(proc.StandardOutput.BaseStream.CopyToAsync(Stream.Null),proc.StandardError.BaseStream.CopyToAsync(Stream.Null));
                    try {proc.WaitForExitAsync(limit.Token).GetAwaiter().GetResult();}
                    catch {if(!proc.HasExited) proc.Kill(true);throw;}
                    io.GetAwaiter().GetResult();
                    if(proc.ExitCode!=0) throw new InvalidDataException("Pinned library unavailable.");
                }
                Run("init","--quiet");
                var archive=Path.Combine(dir.FullName,"modules.zip");
                using(var zip=ZipFile.Open(archive,ZipArchiveMode.Create)) {
                    void Add(string repo,string revision,params string[] paths) {
                        Run("fetch","--depth=1","https://github.com/"+repo+".git",revision);
                        Run(["archive","--format=zip","--output=source.zip",revision,"--",..paths]);
                        using var source=ZipFile.OpenRead(Path.Combine(dir.FullName,"source.zip"));
                        foreach(var entry in source.Entries) {
                            var name=entry.FullName;
                            if(name.StartsWith("src/")) name=name[4..];
                            if(name.Length==0) continue;
                            using var output=zip.CreateEntry(name).Open();
                            using var input=entry.Open();
                            if(name!="blender_cad/solver.py") { input.CopyTo(output);continue; }
                            using var reader=new StreamReader(input);
                            var solver=reader.ReadToEnd().Replace("from scipy.optimize import brute, differential_evolution, minimize, shgo","");
                            using var writer=new StreamWriter(output);
                            writer.Write(Regex.Replace(solver,@"(?m)^( +)(.*= (minimize|brute|shgo|differential_evolution)\()","$1from scipy.optimize import $3\n$1$2"));
                        }
                    }
                    Add("shakystar/mesh-workbench","f9fc2d7f149ef77ad73dee59b4686ee76705b7f3","src/mesh_workbench","LICENSE","THIRD_PARTY_NOTICES.md");
                    Add("mikedh/trimesh","87548dfe8c31cc4d084ebb75873c43290f2bddf4","trimesh","LICENSE.md");
                    Add("Fleynaro/blender-cad","d0739f913749683641357bcfcf3d9794fa4224b1","blender_cad");
                }
                File.Copy(archive,destination+".tmp",true);
                File.Move(destination+".tmp",destination);
            } finally {
                // Git stores loose objects and packs read-only on Windows.
                var options=new EnumerationOptions {RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint};
                foreach(var file in dir.EnumerateFiles("*",options))
                    if(file.IsReadOnly) file.IsReadOnly=false;
                dir.Delete(true);
            }
        }
    }
}

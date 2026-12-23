using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;

namespace ModLab;
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args is ["--preview" or "--preview-parallel" or "--preview-scenes" or "--preview-live" or "--preview-narrow" or "--preview-library" or "--preview-history" or "--preview-review" or "--preview-settings" or "--preview-queue" or "--preview-inspector" or "--preview-connection" or "--preview-loading"]) {
            var app=new Application();
            new Panel().Preview(args[0]=="--preview-parallel",args[0]=="--preview-scenes",args[0]);
            return 0;
        }
#if !MODLAB_NOVA
        if(args is ["--check-host",var folder] && folder.StartsWith("service-") && Guid.TryParseExact(folder[8..],"D",out var key)) {
            try { Checks.HostCheck(Path.Combine(AppContext.BaseDirectory,"..","service-"+key)).GetAwaiter().GetResult(); return 0; }
            catch(Exception e) { File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"host-check.log"),e.ToString()); return 1; }
        }
        if(args is ["--check"]) {
            try { Checks.Run().GetAwaiter().GetResult(); return 0; }
            catch { return 1; }
        }
#endif
        if(args.Length!=0) return 2;
        MakePrivate(Host.Root);
        FileStream gate;
        try { gate=new FileStream(Path.Combine(Host.Root,"manager.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None); }
        catch(IOException) { MessageBox.Show("The Mod AI supervisor is already open."); return 1; }
        using(gate) return new Application {ShutdownMode=ShutdownMode.OnMainWindowClose}.Run(new Panel());
    }
    internal static void MakePrivate(string path)
    {
        // New S2 libraries inherit only the owner's private grant. Leave the
        // existing M4 folders and the user's wider AppData ACLs alone.
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using var identity=WindowsIdentity.GetCurrent();
        var acl=new DirectorySecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new FileSystemAccessRule(identity.User,FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        var folder=new DirectoryInfo(path);
        if(!folder.Exists) folder.Create(acl);
        folder.Refresh();
        if((folder.Attributes&FileAttributes.ReparsePoint)!=0 || !folder.GetAccessControl().AreAccessRulesProtected)
            throw new IOException("Expected a private supervisor folder.");
    }
}

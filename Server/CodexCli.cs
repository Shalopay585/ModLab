#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

// Shared by the manager and broker. Resolve Desktop through its registered package,
// including when Explorer's PATH has never contained the versioned CLI directory.
internal static class CodexCli
{
    const string Family="OpenAI.Codex_2p2nqsd0c76g0";
    const string PackagePattern=@"^OpenAI\.Codex_(\d+\.\d+\.\d+\.\d+)_x64__2p2nqsd0c76g0$";
    const string RelativeExe=@"app\resources\codex.exe";

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetPackagesByPackageFamily(string family,ref uint count,
        [Out] IntPtr[]? names,ref uint length,[Out] char[]? buffer);

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetPackagePathByFullName(string fullName,ref uint length,[Out] char[]? buffer);

    // Only setup and the local status indicator search the host's PATH.
    internal static string? FindInstalled()
    {
        foreach(var item in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')) {
            string dir=item.Trim(' ','"');
            if(!Path.IsPathFullyQualified(dir) || dir.StartsWith(@"\\",StringComparison.Ordinal)) continue;
            string exe=Path.Combine(dir,"codex.exe");
            if(File.Exists(exe)) return exe;
        }
        return Desktop();
    }

    internal static string Resolve(string config)
    {
        string path=File.Exists(config) ? File.ReadAllText(config).Trim() : "";
        if(Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
        if((path.Length==0 || DesktopPath(path)) && Desktop() is string replacement)
            return replacement;
        throw new InvalidDataException("Codex CLI missing. Install Codex Desktop or add codex.exe to the host's PATH and restart the server.");
    }

    static bool DesktopPath(string previous)
    {
        if(!Path.IsPathFullyQualified(previous) || previous.StartsWith(@"\\",StringComparison.Ordinal))return false;
        var package=Directory.GetParent(previous)?.Parent?.Parent;
        return package!=null && Regex.IsMatch(package.Name,PackagePattern) &&
            string.Equals(Path.Combine(package.FullName,RelativeExe),previous,StringComparison.OrdinalIgnoreCase);
    }

    internal static string? Desktop()
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10))return null;
        const int insufficientBuffer=122;
        uint count=0,length=0;
        if(GetPackagesByPackageFamily(Family,ref count,null,ref length,null)!=insufficientBuffer) return null;
        var buffer=new char[length];
        if(GetPackagesByPackageFamily(Family,ref count,new IntPtr[count],ref length,buffer)!=0) return null;
        var packages=new string(buffer).Split('\0',StringSplitOptions.RemoveEmptyEntries)
            .Select(name=>Regex.Match(name,PackagePattern)).Where(match=>match.Success)
            .OrderByDescending(match=>Version.Parse(match.Groups[1].Value));
        foreach(var package in packages) {
            uint size=0;
            if(GetPackagePathByFullName(package.Value,ref size,null)!=insufficientBuffer)continue;
            var path=new char[size];
            if(GetPackagePathByFullName(package.Value,ref size,path)!=0)continue;
            var root=new string(path).TrimEnd('\0');
            if(!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\",StringComparison.Ordinal)) continue;
            var exe=Path.Combine(root,RelativeExe);
            if(File.Exists(exe))return exe;
        }
        return null;
    }
}

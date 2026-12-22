using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

// Desktop updates replace the versioned WindowsApps directory. Resolve only the
// same registered package, never a worker-relative executable or a PATH match.
internal static class CodexCli
{
    const string Family="OpenAI.Codex_2p2nqsd0c76g0";
    const string PackagePattern=@"^OpenAI\.Codex_(\d+\.\d+\.\d+\.\d+)_x64__2p2nqsd0c76g0$";
    const string RelativeExe=@"app\resources\codex.exe";

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetPackagesByPackageFamily(string family,ref uint count,
        [Out] IntPtr[]? names,ref uint length,[Out] char[]? buffer);

    internal static string Resolve(string config)
    {
        string path=File.Exists(config) ? File.ReadAllText(config).Trim() : "";
        if(Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
        if(OperatingSystem.IsWindows() && RegisteredReplacement(path) is string replacement)
            return replacement;
        throw new InvalidDataException("Failed. Codex CLI missing. Check the host's author/cli.txt and Codex installation.");
    }

    static string? RegisteredReplacement(string previous)
    {
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps");
        if(!Path.IsPathFullyQualified(previous)) return null;
        var package=Path.GetRelativePath(root,previous).Split('\\')[0];
        if(!Regex.IsMatch(package,PackagePattern) ||
           !string.Equals(Path.Combine(root,package,RelativeExe),previous,StringComparison.OrdinalIgnoreCase)) return null;

        const int insufficientBuffer=122;
        uint count=0,length=0;
        if(GetPackagesByPackageFamily(Family,ref count,null,ref length,null)!=insufficientBuffer) return null;
        var buffer=new char[length];
        if(GetPackagesByPackageFamily(Family,ref count,new IntPtr[count],ref length,buffer)!=0) return null;
        return new string(buffer).Split('\0',StringSplitOptions.RemoveEmptyEntries)
            .Select(name=>Regex.Match(name,PackagePattern)).Where(match=>match.Success)
            .OrderByDescending(match=>Version.Parse(match.Groups[1].Value))
            .Select(match=>Path.Combine(root,match.Value,RelativeExe)).FirstOrDefault(File.Exists);
    }
}

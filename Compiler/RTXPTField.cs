using System.Security.Cryptography;
using System.Text.RegularExpressions;

internal static partial class PixelCompiler
{
    // Same pinned source as the DXR preview, with procedural callbacks instead of
    // the mesh bridge. The recipe is trusted. No author-controlled includes.
    static string RtxField(string field,int index,out string helpers) {
        const string grammar="Use rtxpt 1, surface, light and field lines in order, with a body after each section name.";
        if(field.Length>32768) throw new InvalidDataException("Limit the entire RTXPT field to 32768 characters.");
        string[] lines=field.Replace("\r\n","\n").Split('\n');
        int light=Array.IndexOf(lines,"light"),main=Array.IndexOf(lines,"field");
        if(lines.Length<7 || lines[1]!="surface" || light<3 || main<=light+1 || main>=lines.Length-1)
            throw new InvalidDataException(grammar);
        string Section(int start,int end,bool kernel=false) {
            string body=string.Join('\n',lines[start..end]);
            if(string.IsNullOrWhiteSpace(body)) throw new InvalidDataException(grammar);
            string snippet=Insert(body,$"field{index}",start+1);
            // Callbacks execute inside the bounded integrator. Keep them pure,
            // flat and unable to re-enter it or issue secondary GPU queries.
            if(Regex.IsMatch(body,@"\b(?:EvaluateNEE|InitEmptyPath|IntegrateRTXPT|TraceSurface|modLabRtx\w*)\b") ||
                (!kernel && Regex.IsMatch(body,@"\b(?:for|Rtx\w*|Report\w*|Scatter\w*|Gather\w*|Trace|Reflection|March|Clouds|CloudLight|SunVisibility)\b")))
                throw new InvalidDataException($"field{index}({start+1},1): Use straight-line surface and light math and public RTXPT helpers only.");
            if(kernel && (Regex.Matches(body,@"\bRtxSurface\b").Count>2 || Regex.Matches(body,@"\bRtxIntegrate\b").Count!=1))
                throw new InvalidDataException("Use one RtxIntegrate call and at most two RtxSurface calls per field.");
            return snippet;
        }
        string surface=Section(2,light),lamp=Section(light+1,main),kernel=Section(main+1,lines.Length,true);
        byte[] library=File.ReadAllBytes("RTXPT_Intro.hlsli");
        if(Convert.ToHexString(SHA256.HashData(library))!="47FAE3DF6234D1EF6AAD1F058D0052249EFD69877F700757B3D8AE1A4949AD1B")
            throw new InvalidDataException("Unexpected NVIDIA shader revision. Rebuild the pinned RTXPT library.");
        var intro=System.Text.Encoding.UTF8.GetString(library).Split('\n');
        helpers=Regex.Replace(File.ReadAllText("RTXPTField.hlsl"),@"// NVIDIA (\d+)-(\d+)",m=>
            string.Join('\n',intro[(int.Parse(m.Groups[1].Value)-1)..int.Parse(m.Groups[2].Value)]))
            .Replace("// SURFACE",surface).Replace("// LIGHT",lamp);
        return kernel;
    }
}

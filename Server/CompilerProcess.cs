using System.Diagnostics;
using System.Text;
using System.Text.Json;

// The child is trusted compiler tooling. It has no entry point for executing a generated assembly.
static class CompilerProcess
{
    record Response(Compiled? Candidate,string? Error,Compiled[]? Parts=null);
    public static void Run(string export,string refs)
    {
        try {
            var input=Console.ReadLine()!;
            if(input.StartsWith('[')) {
                var patches=JsonSerializer.Deserialize<Proposal[]>(input)!;
                var compiled=GameplayCompiler.BuildSet(Target.Available(export),patches,refs);
                Console.WriteLine(JsonSerializer.Serialize(new Response(null,null,compiled)));
                return;
            }
            var proposal=JsonSerializer.Deserialize<Proposal>(input)!;
            var target=Target.Available(export).Single(t=>t.Id==proposal.target);
            Console.WriteLine(JsonSerializer.Serialize(new Response(GameplayCompiler.Build(target,proposal,refs),null)));
        } catch(InvalidDataException e) {
            Console.WriteLine(JsonSerializer.Serialize(new Response(null,e.Message)));
        }
    }

    public static async Task<Compiled[]> Check(ReviewedSource approved,CancellationToken cancellation)
    {
        var root=AppContext.BaseDirectory;
        // A configured worker is mandatory for that deployment. No retries on the
        // local compiler if provisioning, the version check or the guest fails.
        bool guest=File.Exists(Path.Combine(root,"require-guest"));
        var executable=guest?Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe"):Path.Combine(root,"ModHost.exe");
        var info=new ProcessStartInfo(executable) {
            CreateNoWindow=true,UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,
            RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false)
        };
        if(guest) {
            foreach(var arg in new[]{"-NoProfile","-NonInteractive","-File",Path.Combine(root,"Guest.ps1")}) info.ArgumentList.Add(arg);
        } else info.ArgumentList.Add("--compile");
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        stop.CancelAfter(TimeSpan.FromSeconds(guest?160:20));
        cancellation.ThrowIfCancellationRequested();
        using var child=Process.Start(info) ?? throw new InvalidDataException("Compiler failed to start.");
        try {
            var result=child.StandardOutput.ReadToEndAsync();
            var errors=child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            await child.StandardInput.WriteLineAsync(approved.Json);
            if(!guest) child.StandardInput.Close();
            await child.WaitForExitAsync(stop.Token);
            await errors;
            if(guest && child.ExitCode!=0) throw new InvalidDataException("Isolated compiler unavailable or image incompatible.");
            if(child.ExitCode!=0) throw new InvalidDataException("Compiler rejected the method. Simplify the implementation.");
            var response=JsonSerializer.Deserialize<Response>(await result)!;
            return response.Parts ?? throw new InvalidDataException(response.Error);
        } catch(OperationCanceledException) when(!cancellation.IsCancellationRequested) {
            throw new InvalidDataException("Compilation time limit exceeded.");
        } finally {
            if(!child.HasExited) {
                if(guest) child.StandardInput.Close(); // EOF tells the outer guard to destroy its guest.
                else { child.Kill(true);await child.WaitForExitAsync(); }
            }
        }
    }
}

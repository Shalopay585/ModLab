using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace ModLab
{
    // A bounded protocol to a trusted interpreter, never a downloaded executable.
    internal sealed class LogicPort : IDisposable
    {
        readonly Process process;
        Task<string> answer;
        Task write;
        int sequence;
        bool pending;
        readonly Stopwatch elapsed = new Stopwatch();

        public LogicPort(string program)
        {
            string exe=Path.Combine(Application.streamingAssetsPath,"ModLabRunner.exe");
#if UNITY_EDITOR
            exe=Path.GetFullPath(Path.Combine(Application.dataPath,"../../artifacts/Runner/ModLabRunner.exe"));
#endif
            process=Process.Start(new ProcessStartInfo(exe) {
                UseShellExecute=false, CreateNoWindow=true,
                RedirectStandardInput=true, RedirectStandardOutput=true
            });
            try {
                process.StandardInput.AutoFlush=true;
                process.StandardInput.WriteLine(program.Trim().Replace("\r","").Replace('\n','|'));
                answer=process.StandardOutput.ReadLineAsync();
            } catch { Dispose(); throw; }
        }

        public async Task Connect()
        {
            if (await Task.WhenAny(answer,Task.Delay(3500))!=answer || await answer!="READY")
                throw new IOException("The logic runner did not accept the program.");
            answer=null;
        }

        public void Pause() { pending=false; }

        public bool Tick(bool pressed,out int speed,out int decay)
        {
            speed=decay=0;
            if (process.HasExited) throw new IOException("Logic runner stopped.");
            bool apply=false;
            if (answer!=null) {
                if (!answer.IsCompleted) {
                    if (elapsed.ElapsedMilliseconds>500) throw new IOException("Logic runner stalled.");
                    return false;
                }
                write.GetAwaiter().GetResult();
                var parts=answer.GetAwaiter().GetResult()?.Split(' ');
                answer=null;
                if (parts==null || parts.Length!=3 || parts[0]!=sequence.ToString() ||
                    !int.TryParse(parts[1],out speed) || speed<1 || speed>12 ||
                    !int.TryParse(parts[2],out decay) || decay<1 || decay>60)
                    throw new IOException("Invalid gameplay response.");
                apply=pending && elapsed.ElapsedMilliseconds<=250;
                pending=false;
            }
            if (pressed) {
                sequence++;
                pending=true;
                elapsed.Restart();
                write=process.StandardInput.WriteLineAsync("Q "+sequence);
                answer=process.StandardOutput.ReadLineAsync();
            }
            return apply;
        }

        public void Dispose()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) {}
            finally { process.Dispose(); }
        }
    }
}

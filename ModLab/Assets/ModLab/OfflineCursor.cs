#if MODLAB_S1 || MODLAB_LIVE || UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;

namespace ModLab
{
    // Only the one-byte heartbeat travels back to the launcher.
    internal sealed class OfflineCursor : IDisposable
    {
        public static string Scratch => Environment.GetEnvironmentVariable("MODLAB_SCRATCH")
            ?? throw new InvalidOperationException("Use the sandbox launcher.");
        FileStream signal;
        byte sequence;
        bool active;
        double next;

        public void Open()
        {
            signal = new FileStream(Path.Combine(Scratch, "capture.bin"), FileMode.Open,
                FileAccess.Write, FileShare.ReadWrite);
        }

        public void Signal(bool gameplay)
        {
            if (signal == null) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (gameplay == active && now < next) return;
            active = gameplay;
            next = now + 0.1;
            sequence = (byte)((sequence + 1) & 127);
            signal.Position = 0;
            signal.WriteByte((byte)(sequence | (active ? 128 : 0)));
            signal.Flush();
        }

        public void Dispose()
        {
            signal?.Dispose();
            signal = null;
        }
    }
}
#endif

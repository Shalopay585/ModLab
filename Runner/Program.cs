using System;
using System.Globalization;

// Fixture-only interpreter. Never load an assembly or execute native code from a mod.
internal static class Program
{
    static int ReadNumber(string line, string prefix, int max)
    {
        int n;
        if (!line.StartsWith(prefix, StringComparison.Ordinal) ||
            !int.TryParse(line.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out n)
            || n < 1 || n > max) throw new FormatException();
        return n;
    }

    static int Main()
    {
        try {
            // The parent only passes prevalidated, bounded data. No file or network protocol.
            var line = Console.ReadLine();
            if (line == null || line.Length > 256) return 2;
            var code = line.Split('|');
            if (code.Length != 5 || code[0] != "ML1" || code[1] != "on Q" || code[4] != "end") return 2;
            int speed = ReadNumber(code[2], "impulse right ", 12);
            int decay = ReadNumber(code[3], "decay ", 60);
            Console.WriteLine("READY");
            while ((line = Console.ReadLine()) != null) {
                int tick = ReadNumber(line, "Q ", int.MaxValue);
                Console.WriteLine("{0} {1} {2}", tick, speed, decay);
            }
            return 0;
        } catch (Exception) { return 2; }
    }
}

using System;
using System.IO;
using System.Globalization;

namespace ModLab
{
    // This is the complete instruction set understood by the player. No file paths or code.
    public sealed class JumpTable
    {
        public const int States = 8;
        readonly int[] transitions = new int[States * 4];
        int current;

        public JumpTable(string payload)
        {
            if (string.IsNullOrEmpty(payload) || payload.Length > 256)
                throw new InvalidDataException("Missing or oversized jump program.");
            var fields=payload.Split(',');
            if (fields.Length!=transitions.Length+1 || fields[0]!="MLJ1")
                throw new InvalidDataException("Unknown jump program.");
            for (int i=0; i<transitions.Length; i++) {
                if (!int.TryParse(fields[i+1],NumberStyles.None,CultureInfo.InvariantCulture,out int value) ||
                    value/256 >= States || value%256 > 140 || (i%2==0 && value%256!=0))
                    throw new InvalidDataException("Unsafe jump transition.");
                transitions[i]=value;
            }
        }

        public int Step(bool grounded,bool pressed)
        {
            int row=4*current+(grounded?2:0)+(pressed?1:0);
            int result=transitions[row];
            current=result/256;
            return result%256;
        }

        // Explore every reachable state between presses, including arbitrary idle lengths.
        public void VerifySequence(int[] speeds)
        {
            if (speeds==null || speeds.Length<1 || speeds.Length>7)
                throw new InvalidDataException("Invalid jump count.");
            int states=0;
            for(int i=0;i<States;i++) {
                int start=transitions[i*4+3];
                if (start%256!=speeds[0] || speeds[0]==0) throw new InvalidDataException("Missing landing reset.");
                states |= 1<<(start/256);
            }
            for(int press=1;press<=speeds.Length;press++) {
                int next=0, visited=0;
                int expected=press==speeds.Length?0:speeds[press];
                if(press<speeds.Length && expected==0) throw new InvalidDataException("Missing jump.");
                while((states & ~visited)!=0) {
                    for(int i=0;i<States;i++) {
                        int bit=1<<i;
                        if ((states & bit)==0 || (visited & bit)!=0) continue;
                        visited |= bit;
                        states |= 1<<(transitions[i*4]/256);
                        int result=transitions[i*4+1];
                        if(result%256!=expected) throw new InvalidDataException("Jump sequence differs from review.");
                        next |= 1<<(result/256);
                        if(expected==0) states |= next;
                    }
                }
                states=next;
            }
        }

        public void Reset() => current=0;
    }
}

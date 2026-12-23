static partial class Author
{
    static readonly AsyncLocal<string?> Modeling=new();
    internal static TimeSpan DesignWindow(string? ambition)=>TimeSpan.FromMinutes(ambition switch {
        "high"=>30,"mid"=>20,_=>10
    });
    const int DesignPasses=3,FinishPasses=2;
    const string FinishRules="""
        Finishing only. Freeze scope and complexity. Ignore optional improvements, aesthetic targets and
        earlier requests for polish. Make the smallest changes needed to compile, run safely and deliver
        playable core behavior. Simplify broken parts if necessary. If no usable draft exists, implement
        only the smallest working version of the screened request. No new optional features, art, research,
        experiments or prototypes. Reuse available textures or use empty prompts and procedural surfaces.
        Preserve working behavior. Integrate ALL completed models with the existing IDs, parts and
        pivots as-is. Do not remove art to save time. Restrict edits to blockers. Finish promptly.
        """;

    static string ScopeRules(string? ambition)=>ambition switch {
        "high"=>"Allow complex systems, rich interactions and fine visual detail where the request leaves room. Plan a coherent design achievable in three passes.",
        "mid"=>"Balance scope and detail. Build a focused core with a few complementary interactions and distinctive details.",
        _=>"Plan for speed from the outset. Choose one simple approach, the smallest playable scope and just enough detail to convey the idea. Omit optional systems, variations and decoration. Aim to finish on the first draft."
    };

    readonly record struct Pass(bool Finishing,int Number) {
        public string Label=>Finishing?$"Finishing {Number}/{FinishPasses}":Number>DesignPasses?"Integrated refinement":$"Design {Number}/{DesignPasses}";
    }
    static object Timing(Job job,Pass pass=default) {
        int elapsed=Math.Max(0,(int)(DateTimeOffset.UtcNow-job.Started).TotalSeconds);
        return new {
            running=AgentTimeline.Running(),modeling=Modeling.Value??"Blender",
            ambition=job.Ambition??"low",elapsedSeconds=elapsed,
            designSecondsRemaining=pass.Finishing?0:Math.Max(0,(int)DesignWindow(job.Ambition).TotalSeconds-elapsed),
            phase=pass.Number==0?"Brief":pass.Label,
            guidance=pass.Finishing?FinishRules:ScopeRules(job.Ambition)
        };
    }

    // Only creative work receives the deadline token. Validation, finishing and signing
    // keep the player's cancellation token and their own operation limits.
    sealed class AttemptBudget : IDisposable {
        readonly CancellationTokenSource design;
        readonly DateTimeOffset deadline;
        int designs,finishes;
        bool integrated;
        public void ReserveIntegration()=>integrated=true;
        public AttemptBudget(Job job,CancellationToken stop) {
            deadline=job.Started+DesignWindow(job.Ambition);
            design=CancellationTokenSource.CreateLinkedTokenSource(stop);
            var left=deadline-DateTimeOffset.UtcNow;
            if(left<=TimeSpan.Zero) design.Cancel();
            else design.CancelAfter(left);
        }
        public CancellationToken DesignToken=>design.Token;
        public bool Expired=>design.IsCancellationRequested || DateTimeOffset.UtcNow>=deadline;
        public bool CanImprove=>designs<DesignPasses+(integrated?1:0) && !Expired && finishes==0;
        public bool CanRepair=>finishes<FinishPasses;
        public Pass Begin() {
            if(CanImprove) return new(false,++designs);
            if(CanRepair) return new(true,++finishes);
            throw new InvalidDataException("Finishing attempts exhausted. No verified revision.");
        }
        public void Dispose()=>design.Dispose();
    }
}

using System.Text.Json;
using System.Text.RegularExpressions;

static partial class Author
{
    // The broker owns speculative work. Do not let a late provider write into a completed job.
    sealed class ParallelWork(CancellationToken deadline):IAsyncDisposable
    {
        readonly CancellationTokenSource stop=CancellationTokenSource.CreateLinkedTokenSource(deadline);
        public CancellationToken Token=>stop.Token;
        public Task<string?>? Research;
        // Hold one immutable asset batch across the proxy correction and its independent
        // review. Never start a second writer to the same model or texture cache.
        public Task? Assets;
        public async Task DrainAssets() {
            var batch=Assets;
            Assets=null;
            if(batch==null)return;
            try {await batch;}
            catch {
                if(batch.Exception?.Flatten().InnerExceptions.OfType<InvalidDataException>().FirstOrDefault() is {} denial)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(denial).Throw();
                throw;
            }
        }
        public Task<byte[]?> Cover=Task.FromResult<byte[]?>(null);
        public async ValueTask DisposeAsync() {
            using var cleanup=stop;
            stop.Cancel();
            try {await Task.WhenAll(Cover,Research??Task.CompletedTask,DrainAssets());}
            catch(OperationCanceledException) {}
        }
    }

#if MODLAB_DIRECT
    internal static string SavedWork(string work) {
        try {
            var saved=JsonSerializer.Deserialize<Checkpoint>(File.ReadAllText(Path.Combine(work,"checkpoint.json")));
            int scripts=saved?.Draft?.files?.Length??Directory.GetFiles(work,"unit-*.json").Length;
            string models=Path.Combine(work,"models");
            int assets=Directory.Exists(models)?Directory.EnumerateDirectories(models).Count(d=>File.Exists(Path.Combine(d,"ready"))):0;
            int tiles=Directory.GetFiles(work,"texture-*.png").Length;
            return $"Saved work · {scripts} scripts, {assets} completed models, {tiles} textures in this attempt. Installed mods unchanged.";
        } catch(Exception) {return "Saved work · No readable checkpoint in this attempt. Installed mods unchanged.";}
    }

    static int Controls(string keys) {
        if(keys=="click") return 1;
        if(keys.Length>4 || keys.Any(c=>!char.IsAsciiLetter(c))) throw new InvalidDataException("Invalid input sequence.");
        int packed=0;
        for(int i=0;i<keys.Length;i++) packed|=char.ToUpperInvariant(keys[i])<<(i*8);
        return packed;
    }
    static int Delay(Plugin draft)=>Math.Max(draft.previewKey is "click" or {Length:<=1}?1:24*draft.previewKey.Length-6,
        (int)Math.Round(draft.previewDelay*30));

    static ModelResult PreviewPart(ModelRequest model,ModelKit library) {
        var key=Hash(JsonSerializer.Serialize(model));
        if(library.Live.TryGetValue(key,out var ready))return ready;
        var dimensions=Regex.Match(model.brief,@"^(\d+(?:\.\d+)?)\s*x\s*(\d+(?:\.\d+)?)\s*x\s*(\d+(?:\.\d+)?)",RegexOptions.IgnoreCase);
        float Size(int index)=>dimensions.Success && float.TryParse(dimensions.Groups[index].Value,
            System.Globalization.CultureInfo.InvariantCulture,out float value)?Math.Clamp(value,.01f,40):1;
        float height=Size(2);
        float y=model.brief.Contains("top",StringComparison.OrdinalIgnoreCase)?-height/2:
            Regex.IsMatch(model.brief,"feet|base|bottom",RegexOptions.IgnoreCase)?height/2:0;
        var names=model.parts.Length>0?model.parts:["Proxy"];
        var parts=names.Select((name,i)=>new Piece(name,-1,"box",[0,0,0],
            [(i-(names.Length-1)*.5f)*Size(1)/names.Length,y,0],
            [Size(1)/names.Length,height,Size(3)],[0,0,0],"7DB6D5")).ToArray();
        return new(key,"",MeshData(new Geometry(parts),model.parts));
    }
#endif
}

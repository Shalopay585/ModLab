#nullable enable annotations
using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ModLab;

// The per-install authority is outside the supervisor's staged game, worker,
// source export and mod library. Only MACs cross the loopback connection.
internal static class LocalProof
{
#if MODLAB_VERSIONED
    public const string ReleaseHeader="X-ModLab-Release";
    public static string Release=>typeof(LocalProof).Assembly.GetName().Version!.ToString(3);
    public static string Build(string game)=>Release+"/"+game.Trim();
#endif
    public const string Header="X-ModLab-Owner";
    static byte[] Sign(string purpose,string data,string? ownerPath=null) {
        var key=File.ReadAllBytes(ownerPath??Path.Combine(AppContext.BaseDirectory,"..","private","owner.key"));
        if(key.Length!=32) throw new InvalidDataException("Local authority unavailable.");
        try {return HMACSHA256.HashData(key,Encoding.UTF8.GetBytes(purpose+"\n"+data));}
        finally {CryptographicOperations.ZeroMemory(key);}
    }
    public static string Request(string verb,string address,string body,string stamp,string? ownerPath=null)=>
        Convert.ToHexString(Sign("request",stamp+"\n"+verb+"\n"+address+"\n"+body,ownerPath));
    static byte[] Artifact(string manifest,byte[] bytes)=>Encoding.UTF8.GetBytes("direct/2\n"+manifest+"\n"+Convert.ToHexString(SHA256.HashData(bytes)));
#if MODLAB_SUPERVISOR
    public static bool Verify(string proof,string manifest,byte[] bytes,byte[] paired=null) {
        if(string.IsNullOrEmpty(proof) || proof.Length>1024) return false;
        // Sky signed the two earlier scenes with its own key. Only accept
        // that key for its exact game ID, and only in builds that embed it.
        var resource="Publisher";
        if(manifest.Contains("8673FF2EB1E5BFFB6DB7E3351DA159172A0C8F6AB81C0FB4BB00B7CA7126B967",StringComparison.Ordinal)) {
            using var doc=System.Text.Json.JsonDocument.Parse(manifest);
            if(doc.RootElement.GetProperty("game").GetString()=="8673FF2EB1E5BFFB6DB7E3351DA159172A0C8F6AB81C0FB4BB00B7CA7126B967"
                && typeof(LocalProof).Assembly.GetManifestResourceInfo("SkyPublisher")!=null)resource="SkyPublisher";
        }
        using var stream=typeof(LocalProof).Assembly.GetManifestResourceStream(resource);
        using var buffer=new MemoryStream();
        stream.CopyTo(buffer);
        using var key=RSA.Create();
        key.ImportSubjectPublicKeyInfo(paired??buffer.ToArray(),out _);
        try {return key.VerifyData(Artifact(manifest,bytes),Convert.FromBase64String(proof),HashAlgorithmName.SHA256,RSASignaturePadding.Pss);}
        catch(FormatException) {return false;}
    }
#else
    public static string Seal(string manifest,byte[] bytes) {
        var raw=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"..","private","publisher.pk8"));
        using var key=RSA.Create();
        try {key.ImportPkcs8PrivateKey(raw,out _);}
        finally {CryptographicOperations.ZeroMemory(raw);}
        return Convert.ToBase64String(key.SignData(Artifact(manifest,bytes),HashAlgorithmName.SHA256,RSASignaturePadding.Pss));
    }
#endif
    public static bool Matches(string actual,string expected)=>actual?.Length==64 &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual),Encoding.ASCII.GetBytes(expected));

    internal sealed class Client : DelegatingHandler
    {
        readonly string? ownerPath;
        public Client(HttpMessageHandler inner,string? ownerPath=null):base(inner){this.ownerPath=ownerPath;}
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken token) {
            string body=message.Content==null?"":await message.Content.ReadAsStringAsync(token);
            string stamp=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+"."+Guid.NewGuid().ToString("N");
            message.Headers.Add(Header,stamp+"."+Request(message.Method.Method,message.RequestUri!.PathAndQuery,body,stamp,ownerPath));
            return await base.SendAsync(message,token);
        }
    }
}

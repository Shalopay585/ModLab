using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace ModLab
{
    // Shared with the standalone networking checks. Never passes an invitation to the prompt API.
    internal sealed class PeerLink
    {
        public const string Protocol="author-7";
        public const string Healthy="modlab-author-7";
        readonly string address,pin,credential;
        public string Device {get {return credential.Substring(0,32);}}
        static bool Hex(string s,int length) {return s.Length==length && Array.TrueForAll(s.ToCharArray(),Uri.IsHexDigit);}
        static bool Allowed(string value)
        {
            IPAddress ip;
            if(!IPAddress.TryParse(value,out ip) || value!=ip.ToString()) return false;
            var b=ip.GetAddressBytes();
            return b.Length==4 && (value=="127.0.0.1" || b[0]==26 || b[0]==10 ||
                (b[0]==172 && b[1]>=16 && b[1]<=31) || (b[0]==192 && b[1]==168));
        }
        static string[] Parse(string text,string prefix)
        {
            if (text==null || text.Length>256) throw new InvalidDataException("Copy the complete invitation first.");
            var fields=text.Trim().Split('|');
            if(fields.Length!=4 || fields[0]!=prefix || !Allowed(fields[1]) || !Hex(fields[2],64))
                throw new InvalidDataException("Invalid connection details. Copy the complete invitation.");
            return fields;
        }
        PeerLink(string host,string fingerprint,string auth)
        {
            if(auth.Length!=97 || auth[32]!='.' || !Hex(auth.Substring(0,32),32) || !Hex(auth.Substring(33),64))
                throw new InvalidDataException("Invalid device credential.");
            address=host;pin=fingerprint;credential=auth;
        }
        static HttpClient Client(string host,string fingerprint)
        {
            var handler=new HttpClientHandler {UseProxy=false,AllowAutoRedirect=false,UseCookies=false};
            handler.ServerCertificateCustomValidationCallback=(request,cert,chain,errors)=>{
                // Unity Mono may pass a relative URI here. The base URI is fixed and redirects are disabled.
                if(cert==null ||
                    cert.NotAfter.ToUniversalTime()<=DateTime.UtcNow || cert.NotBefore.ToUniversalTime()>DateTime.UtcNow) return false;
                using(var sha=SHA256.Create()) {
                    string actual=BitConverter.ToString(sha.ComputeHash(cert.RawData)).Replace("-","");
                    return string.Equals(actual,fingerprint,StringComparison.OrdinalIgnoreCase);
                }
            };
            var http=new HttpClient(handler) {BaseAddress=new Uri("https://"+host+":48738/"),
                Timeout=TimeSpan.FromSeconds(30),MaxResponseContentBufferSize=256*1024*1024};
            http.DefaultRequestHeaders.Add("X-ModLab",Protocol);
            return http;
        }
        #if MODLAB_SUPERVISOR
        public static async Task<PeerLink> Local(string host,string fingerprint,Action<string> display)
        {
            if(!Allowed(host) || !Hex(fingerprint,64)) throw new InvalidDataException("Invalid private host.");
            var nonce=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var code=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(fingerprint+nonce))).Substring(0,10);
            using var http=Client(host,fingerprint);
            http.Timeout=TimeSpan.FromSeconds(65);
            http.MaxResponseContentBufferSize=256;
            using var req=new HttpRequestMessage(HttpMethod.Post,"local-pair");
            req.Headers.Add("X-Pair-Nonce",nonce);
            display(code);
            using var response=await http.SendAsync(req);
            if(!response.IsSuccessStatusCode) throw new InvalidDataException("Pairing timed out or was declined.");
            return new PeerLink(host,fingerprint,await response.Content.ReadAsStringAsync());
        }
#endif
        public static async Task<PeerLink> Pair(string invitation)
        {
            string[] parts=Parse(invitation,"ML4");
            if(!Hex(parts[3],64)) throw new InvalidDataException("Invalid invitation.");
            using(var http=Client(parts[1],parts[2]))
            using(var req=new HttpRequestMessage(HttpMethod.Post,"pair")) {
                req.Headers.Add("X-Invite",parts[3]);
                using(var response=await http.SendAsync(req).ConfigureAwait(false)) {
                    if(response.StatusCode==HttpStatusCode.Forbidden)
                        throw new InvalidDataException("Invitation expired or already used. Ask the host for a new one.");
                    response.EnsureSuccessStatusCode();
                    return new PeerLink(parts[1],parts[2],await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
            }
        }
        public HttpClient Connect()
        {
            var http=Client(address,pin);
            http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",credential);
            return http;
        }
        public void Save(string path)
        {
            string tmp=path+".new";
            File.WriteAllText(tmp,"DEVICE|"+address+"|"+pin+"|"+credential);
            if(File.Exists(path)) File.Replace(tmp,path,null);
            else File.Move(tmp,path);
        }
        public static PeerLink Load(string path)
        {
            var parts=Parse(File.ReadAllText(path),"DEVICE");
            return new PeerLink(parts[1],parts[2],parts[3]);
        }
    }
}

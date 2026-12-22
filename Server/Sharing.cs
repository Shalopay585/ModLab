using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

// One explicitly selected private interface. Discovery never broadcasts credentials.
sealed class Sharing : IDisposable
{
    public const int Port=48738;
    public IPAddress Address {get;}
    public X509Certificate2 Certificate {get;}
    readonly string inviteFile,clientsFile;
    readonly Dictionary<string,string> clients;
    readonly object gate=new();
    byte[]? invitation;
    DateTimeOffset deadline;

    static IPAddress Select(string name)
    {
        if(name=="loopback-test") return IPAddress.Loopback;
        var adapter=NetworkInterface.GetAllNetworkInterfaces().SingleOrDefault(n=>
            n.OperationalStatus==OperationalStatus.Up && n.Name.Equals(name,StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("No active adapter named "+name+". Connect the VPN or choose your LAN adapter.");
        foreach(var entry in adapter.GetIPProperties().UnicastAddresses) {
            var ip=entry.Address;
            if(ip.AddressFamily!=AddressFamily.InterNetwork) continue;
            var b=ip.GetAddressBytes();
            if(b[0]==10 || b[0]==192 && b[1]==168 || b[0]==172 && b[1]>=16 && b[1]<=31 ||
                b[0]==26 && (adapter.Description.Contains("Radmin",StringComparison.OrdinalIgnoreCase) ||
                    adapter.Name.Equals("Radmin VPN",StringComparison.OrdinalIgnoreCase))) return ip;
        }
        throw new InvalidOperationException("Selected adapter has no private IPv4 or Radmin VPN address.");
    }

    public Sharing(string root,string adapter)
    {
        Address=Select(adapter);
        var dir=Directory.CreateDirectory(Path.Combine(root,"private")).FullName;
        inviteFile=Path.Combine(dir,"Invite.txt");
        clientsFile=Path.Combine(dir,"paired.json");
        clients=File.Exists(clientsFile)?JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(clientsFile))!:new();
        var path=Path.Combine(dir,"host.pfx");
        if(!File.Exists(path)) {
            using var key=RSA.Create(2048);
            var req=new CertificateRequest("CN=ModLab private host",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            var san=new SubjectAlternativeNameBuilder();
            san.AddIpAddress(Address);
            req.CertificateExtensions.Add(san.Build());
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection {new Oid("1.3.6.1.5.5.7.3.1")},false));
            using var cert=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(2));
            File.WriteAllBytes(path,cert.Export(X509ContentType.Pfx));
        }
        Certificate=X509CertificateLoader.LoadPkcs12FromFile(path,null);
        if(Certificate.NotAfter.ToUniversalTime()<=DateTime.UtcNow) throw new InvalidOperationException("Host certificate expired. Rotate it and re-pair.");
    }

    static string Secret()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    static byte[] Digest(string text)=>SHA256.HashData(Encoding.ASCII.GetBytes(text));
    void Save()
    {
        File.WriteAllText(clientsFile+".tmp",JsonSerializer.Serialize(clients));
        File.Move(clientsFile+".tmp",clientsFile,true);
    }
    public void Invite()
    {
        lock(gate) {
            var code=Secret();
            invitation=Digest(code);
            deadline=DateTimeOffset.UtcNow.AddMinutes(15);
            string pin=Certificate.GetCertHashString(HashAlgorithmName.SHA256);
            File.WriteAllText(inviteFile,$"ML4|{Address}|{pin}|{code}");
            Console.WriteLine("One-use invitation ready for 15 minutes. Send only the contents of:");
            Console.WriteLine(inviteFile);
        }
    }
    public string Fingerprint=>Certificate.GetCertHashString(HashAlgorithmName.SHA256);
    TaskCompletionSource<bool>? pending;
    string? pendingCode;
    public async Task<string?> Request(string nonce,IPAddress remote,bool managed,CancellationToken token) {
        if(nonce.Length!=64 || !nonce.All(Uri.IsHexDigit) || !OnNetwork(remote)) return null;
        var code=Convert.ToHexString(Digest(Fingerprint+nonce))[..10];
        var answer=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(gate) {
            if(pending!=null || clients.Count>=128) return null;
            pending=answer;
            pendingCode=code;
        }
        try {
            Console.WriteLine(managed?$"MODLAB pair {remote} {code}":$"Verify {code} on {remote}, then enter allow {code}");
            if(!await answer.Task.WaitAsync(TimeSpan.FromSeconds(55),token))return null;
            lock(gate) return Issue();
        } catch(TimeoutException) {return null;}
        finally {
            lock(gate) {pending=null;pendingCode=null;}
            if(managed) Console.WriteLine("MODLAB pair-end");
        }
    }
    public void Decide(string code,bool allow) {
        lock(gate) if(code==pendingCode)pending?.TrySetResult(allow);
    }
    bool OnNetwork(IPAddress peer) {
        if(peer.AddressFamily!=AddressFamily.InterNetwork) return false;
        var adapter=NetworkInterface.GetAllNetworkInterfaces().SelectMany(n=>n.GetIPProperties().UnicastAddresses)
            .FirstOrDefault(p=>p.Address.Equals(Address));
        if(adapter==null || adapter.PrefixLength<8) return false;
        return Address.GetAddressBytes().Zip(peer.GetAddressBytes()).Zip(adapter.IPv4Mask.GetAddressBytes())
            .All(x=>((x.First.First^x.First.Second)&x.Second)==0);
    }
    public async Task Advertise(CancellationToken stop) {
        try {
            var nic=NetworkInterface.GetAllNetworkInterfaces().SelectMany(n=>n.GetIPProperties().UnicastAddresses)
                .First(p=>p.Address.Equals(Address));
            if(nic.PrefixLength is <8 or >30) return;
            var broadcast=IPAddress.IsLoopback(Address)?Address:
                new IPAddress(Address.GetAddressBytes().Zip(nic.IPv4Mask.GetAddressBytes(),(a,b)=>(byte)(a|~b)).ToArray());
            using var udp=new UdpClient(new IPEndPoint(Address,0)){EnableBroadcast=true};
            var bytes=Encoding.ASCII.GetBytes("ModLab7 "+Fingerprint);
            while(!stop.IsCancellationRequested) {
                await udp.SendAsync(bytes,new IPEndPoint(broadcast,48737),stop);
                await Task.Delay(1400,stop);
            }
        } catch(OperationCanceledException) {} catch(SocketException) {} catch(InvalidOperationException) {}
    }
    public string? Pair(string secret)
    {
        lock(gate) {
            if(invitation==null || DateTimeOffset.UtcNow>=deadline || secret.Length!=64 ||
                !CryptographicOperations.FixedTimeEquals(invitation,Digest(secret))) return null;
            invitation=null;
            File.Delete(inviteFile);
            return Issue();
        }
    }
    string Issue() {
            string token=Secret(),id=Guid.NewGuid().ToString("N");
            clients.Add(id,Convert.ToHexString(Digest(token)));
            Save();
            Console.WriteLine("Paired device "+id);
            return id+"."+token;
    }
    public string? Identify(string credential)
    {
        if(credential.Length!=97 || credential[32]!='.') return null;
        string id=credential[..32];
        lock(gate) {
            if(!clients.TryGetValue(id,out var hash)) return null;
            return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(hash),Digest(credential[33..]))?id:null;
        }
    }
    public void Revoke(string id)
    {
        lock(gate) {
            if(!clients.Remove(id)) {Console.WriteLine("Unknown device. Type list.");return;}
            Save();
            Console.WriteLine("Revoked "+id);
        }
    }
    public string Devices() {lock(gate) return string.Join(' ',clients.Keys);}
    public void Show()
    {
        lock(gate) Console.WriteLine("Paired devices: "+(clients.Count==0?"none":string.Join(", ",clients.Keys)));
    }
    public void Expire()
    {
        lock(gate) if(invitation!=null && deadline<=DateTimeOffset.UtcNow) {
            invitation=null;
            File.Delete(inviteFile);
        }
    }
    public void Dispose()
    {
        lock(gate) {
            invitation=null;
            File.Delete(inviteFile);
            Certificate.Dispose();
        }
    }
}

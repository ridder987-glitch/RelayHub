using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

internal sealed record Hub(string Host,int Listen,string Lan){
    internal static string Home=>
#if DEBUG
        Path.Combine(AppContext.BaseDirectory,"sandbox");
#else
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RelayHubData");
#endif
    internal static string Selector=>Path.Combine(Home,"server.thumbprint");
    internal static string Config=>Path.Combine(Home,"host.json");
    internal static Hub Settings=>JsonSerializer.Deserialize<Hub>(File.ReadAllText(Config))!;
    internal static int Port=>File.Exists(Config)?Settings.Listen:41648;
    internal static string Pin{get{using var cert=ManagedCertificate.Read();return Convert.ToBase64String(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));}}
    internal static void Save(string path,byte[] data){
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllBytes(tmp,data);File.Move(tmp,path,true);}finally{File.Delete(tmp);}
    }
    internal static int Provision(string[] args){
        try{
            string Arg(string flag){int i=Array.IndexOf(args,flag);return i<0?"":args[i+1];}
            string host=Arg("--host").Trim();
            if(!int.TryParse(Arg("--port"),out int port)||port is <1024 or >65535 or 41647)return 2;
            if(Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4)||host.Contains('_'))return 3;
            string lan=Dns.GetHostAddresses(Dns.GetHostName()).FirstOrDefault(a=>a.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork&&!IPAddress.IsLoopback(a))?.ToString()??"127.0.0.1";
            var config=new Hub(host,port,lan);
            Directory.CreateDirectory(Home);
            ManagedCertificate.Issue(config);
            Save(Config,JsonSerializer.SerializeToUtf8Bytes(config));
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
    }
}
internal sealed class ManagedCertificate:IDisposable {
    static string FileAt(string f)=>Path.Combine(Hub.Home,f);
    static readonly object gate=new();
    static byte[] Protect(byte[] bytes)=>ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser);
    static byte[] Unprotect(byte[] bytes)=>ProtectedData.Unprotect(bytes,null,DataProtectionScope.CurrentUser);
    internal static X509Certificate2 Read()=>X509CertificateLoader.LoadPkcs12(Unprotect(File.ReadAllBytes(FileAt("leaf.bin"))),null,X509KeyStorageFlags.UserKeySet);
    static RSA Key(string name){
        string path=FileAt(name);var rsa=RSA.Create(3072);
        if(File.Exists(path))rsa.ImportPkcs8PrivateKey(Unprotect(File.ReadAllBytes(path)),out _);
        else{
            if(File.Exists(Hub.Selector)||File.Exists(FileAt("root.pem"))&&name=="issuer.bin")throw new CryptographicException("Missing key. Restore your RelayHubData backup.");
            Hub.Save(path,Protect(rsa.ExportPkcs8PrivateKey()));
        }
        return rsa;
    }
    internal static void Issue(Hub cfg){
        lock(gate){
            using var guard=new Mutex(false,@"Local\RelayHub-Issue");
            if(!guard.WaitOne(15000))throw new TimeoutException();
            try{
                var now=DateTimeOffset.UtcNow;
                using RSA issuer=Key("issuer.bin"),leaf=Key("identity.bin");
                var rootPath=FileAt("root.pem");
                if(!File.Exists(rootPath)){
                    if(File.Exists(Hub.Selector))throw new CryptographicException("Restore missing root.pem");
                    var req=new CertificateRequest("CN=RelayHub Private CA "+Guid.NewGuid().ToString("N"),issuer,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                    req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,true,0,true));
                    req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign|X509KeyUsageFlags.CrlSign,true));
                    req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey,false));
                    using var ca=req.CreateSelfSigned(now.AddMinutes(-10),now.AddYears(15));
                    Hub.Save(rootPath,System.Text.Encoding.ASCII.GetBytes(ca.ExportCertificatePem()));
                }
                using var pub=X509Certificate2.CreateFromPem(File.ReadAllText(rootPath));
                using var signer=pub.CopyWithPrivateKey(issuer);
                var request=new CertificateRequest("CN=RelayHub",leaf,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                var san=new SubjectAlternativeNameBuilder();
                foreach(string name in new[]{cfg.Host,cfg.Lan,"localhost","127.0.0.1"}.Distinct()){
                    if(IPAddress.TryParse(name,out var addr))san.AddIpAddress(addr);else san.AddDnsName(name);
                }
                request.CertificateExtensions.Add(san.Build());
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.1")},false));
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
                using var issued=request.Create(signer,now.AddMinutes(-5),now.AddDays(365),RandomNumberGenerator.GetBytes(16));
                using var pair=issued.CopyWithPrivateKey(leaf);
                Hub.Save(FileAt("leaf.bin"),Protect(pair.Export(X509ContentType.Pfx)));
                Hub.Save(Hub.Selector,System.Text.Encoding.ASCII.GetBytes(pair.Thumbprint));
            }finally{guard.ReleaseMutex();}
        }
    }
    readonly System.Threading.Timer timer;
    readonly Action<string> log;
    X509Certificate2 current;
    readonly List<X509Certificate2> old=[];
    bool disposed;
    ManagedCertificate(Action<string> report){
        log=report;current=Read();Check();
        timer=new(_=>Check(),null,TimeSpan.FromHours(12),TimeSpan.FromHours(12));
    }
    internal static ManagedCertificate Open(Action<string> log)=>new(log);
    internal X509Certificate2 Current=>Volatile.Read(ref current);
    internal void Check(bool force=false){
        lock(gate){
            if(disposed)return;
            try{
                if(!force&&current.NotAfter.ToUniversalTime()>DateTime.UtcNow.AddDays(30))return;
                Issue(Hub.Settings);var next=Read();
                old.Add(Interlocked.Exchange(ref current,next));
                log("TLS certificate renewed.");
            }catch(Exception e){log("TLS renewal failed: "+e.Message);if(force)throw;}
        }
    }
    public void Dispose(){lock(gate){disposed=true;timer.Dispose();current.Dispose();foreach(var c in old)c.Dispose();}}
}

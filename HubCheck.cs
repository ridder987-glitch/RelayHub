#if DEBUG
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.IO.Compression;
using System.Text.Json;
internal static class HubCheck {
    internal static async Task<int> Run(){
        void Require(bool condition){if(!condition)throw new Exception("RelayHub check failed");}
        string[] setup=["--host","127.0.0.1","--port","41939"];
        Require(Hub.Provision(setup)==0&&Hub.Port==41939);
        string pin=Hub.Pin;
        Require(Hub.Provision(setup)==0&&Hub.Pin==pin);
        using var root=X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(Hub.Home,"root.pem")));
        await using var srv=new RoomServer(41939,localTls:true);
        await srv.StartAsync();
        var lan=LanCheck.Inspect(Hub.Settings with {Lan="127.0.0.1"});
        Require(!lan.Local&&lan.Listening&&lan.Covered);
        var missing=LanCheck.Inspect(Hub.Settings with {Lan="192.0.2.99"});
        Require(!missing.Covered&&!missing.Listening);
        Console.WriteLine("PASS local listener and certificate diagnostics");
        async Task<string> Verify(){
            string thumb="";
            using var client=new HttpClient(new HttpClientHandler{UseProxy=false,ServerCertificateCustomValidationCallback=(_,cert,_,errors)=>{
                if(cert==null||(errors&~System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors)!=0)return false;
                using var chain=new X509Chain();
                chain.ChainPolicy.TrustMode=X509ChainTrustMode.CustomRootTrust;chain.ChainPolicy.CustomTrustStore.Add(root);
                chain.ChainPolicy.RevocationMode=X509RevocationMode.NoCheck;
                thumb=cert.Thumbprint;
                return chain.Build(cert)&&Convert.ToBase64String(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()))==pin;
            }}){BaseAddress=new Uri("https://127.0.0.1:41939")};
            var res=await client.PostAsJsonAsync("/v2/rooms",new{game="check",name="Practice",version=1,capacity=8});
            res.EnsureSuccessStatusCode();
            string id=(await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
            for(int i=1;i<8;i++)(await client.PostAsJsonAsync("/v2/rooms/"+id+"/join",new{game="check",version=1})).EnsureSuccessStatusCode();
            var snap=srv.Inspect();Require(snap.Rooms.Single().Players==8&&snap.Rooms.Single().Capacity==8&&snap.Admin!.Players.Length==8);
            Require(srv.KickPlayer(snap.Admin!.Players.First(p=>p.Role!="Host").Id)&&srv.Inspect().Rooms.Single().Players==7);
            srv.Kick(id);Require(srv.Inspect().Rooms.Length==0);
            return thumb;
        }
        var first=await Verify();srv.RenewNow();var second=await Verify();
        Require(first!=second&&Hub.Pin==pin);
        Dashboard.ExportKit(Path.Combine(Hub.Home,"sample.zip"),"practice",4);
        using var zip=ZipFile.OpenRead(Path.Combine(Hub.Home,"sample.zip"));
        Require(zip.GetEntry("START-HERE.md")!=null&&zip.GetEntry("sample/main.c")!=null&&zip.GetEntry("romfs/relayhub.pem")!=null&&zip.GetEntry("include/relayhub_config.h")!=null&&!zip.Entries.Any(e=>e.FullName.EndsWith(".bin")||e.FullName.EndsWith(".key")));
        Console.WriteLine("PASS setup, repair, private trust, live leaf rotation, unchanged SPKI, 8-player TLS, admin kick, close and SDK export");
        return 0;
    }
}
#endif

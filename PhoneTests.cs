#if DEBUG
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Net.Http.Json;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Net.WebSockets;
internal static partial class PhoneTests
{
    private const string WatchPath="admin/watch";
    private sealed record Cursor(string Epoch,long Id);
    private sealed class Feed(HttpResponseMessage response,StreamReader input,Cursor? cursor):IDisposable
    {
        private Cursor? last=cursor;
        public static async Task<Feed> Open(HttpClient client,Cursor? after=null){
            if(client.DefaultRequestHeaders.Authorization!=null)throw new Exception("Watch must use the certificate alone.");
            using var req=new HttpRequestMessage(HttpMethod.Get,WatchPath);
            if(after!=null){
                req.Headers.Add("X-Watch-Epoch",after.Epoch);
                req.Headers.Add("X-Watch-After",after.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            var res=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead);
            try{
                res.EnsureSuccessStatusCode();
                if(res.Content.Headers.ContentType?.MediaType!="application/x-ndjson"||res.Headers.CacheControl?.NoStore!=true)
                    throw new Exception("Watch needs uncached NDJSON.");
                return new(res,new StreamReader(await res.Content.ReadAsStreamAsync()),after);
            }catch{res.Dispose();throw;}
        }
        public async Task<Cursor> Expect(string kind,int count=0,int rooms=0,int players=0,bool live=true,bool lockdown=false){
            using var deadline=new CancellationTokenSource(5000);
            string line=await input.ReadLineAsync(deadline.Token)??throw new Exception($"Watch ended before {kind}.");
            using var doc=JsonDocument.Parse(line);
            var item=doc.RootElement;
            string? epoch=item.GetProperty("epoch").GetString();
            long id=item.GetProperty("id").GetInt64();
            // Reject extra fields such as room identifiers, credentials, names and IP addresses.
            if(item.EnumerateObject().Count()!=8||item.GetProperty("lockdown").GetBoolean()!=lockdown||!Guid.TryParseExact(epoch,"N",out _)||id<0||
                    item.GetProperty("kind").GetString()!=kind||item.GetProperty("count").GetInt32()!=count||
                    item.GetProperty("rooms").GetInt32()!=rooms||item.GetProperty("players").GetInt32()!=players||
                    item.GetProperty("live").GetBoolean()!=live)
                throw new Exception($"Incorrect watch event, expected {kind} with {count} changes, {rooms} rooms and {players} players.");
            if(last!=null&&last.Epoch==epoch&&id!=last.Id+(kind=="status"?0:1))
                throw new Exception($"Missing or repeated watch event before {kind}.");
            return last=new Cursor(epoch!,id);
        }
        public async Task Ended(){
            using var deadline=new CancellationTokenSource(5000);
            if(await input.ReadLineAsync(deadline.Token)!=null)throw new Exception("Inactive watch still received events.");
        }
        public void Dispose(){input.Dispose();response.Dispose();}
    }

    private static async Task Ready(ClientWebSocket peer,CancellationToken ct,bool resume=false){
        byte[] frame=new byte[64];
        int length=0;
        ValueWebSocketReceiveResult part;
        do{
            part=await peer.ReceiveAsync(frame.AsMemory(length),ct);
            length+=part.Count;
            if(part.MessageType!=WebSocketMessageType.Text||length>=frame.Length)
                throw new Exception("Unexpected relay ready frame.");
        }while(!part.EndOfMessage);
        if(resume){
            using var ready=JsonDocument.Parse(frame.AsMemory(0,length));
            if(ready.RootElement.GetProperty("event").GetString()!="ready"||!ready.RootElement.GetProperty("resume").GetBoolean())
                throw new Exception("Relay recovery was not negotiated.");
            return;
        }
        if(!frame.AsSpan(0,length).SequenceEqual("{\"event\":\"ready\"}"u8))
            throw new Exception("Relay was not ready.");
    }

    internal static async Task<int> Run(){
        var profile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".relayhub","phones.json");
        if(PhoneAccess.AccountFile(null)!=profile)throw new Exception("Phone profile path mismatch.");
        var folder=Directory.CreateTempSubdirectory("3ds-phone-tests-");
        try{return await RunInDirectory(folder.FullName);}
        finally{folder.Delete(recursive:true);}
    }
    private static async Task<int> RunInDirectory(string directory){
        static X509Certificate2 Phone(){
            using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var req=new CertificateRequest("CN=Test Phone",key,HashAlgorithmName.SHA256);
            using var cert=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-3),DateTimeOffset.UtcNow.AddDays(1));
            return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx),null,X509KeyStorageFlags.UserKeySet);
        }
        var password=Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
        // Reproduce the on-disk schema from before usernames were supported.
        string configPath=Path.Combine(directory,"phones.json");
        if(PhoneAccess.AccountFile(directory)!=configPath)throw new Exception("Test store escaped sandbox.");
        File.WriteAllText(configPath,"{");
        if(new PhoneAccess(directory).Problem==null)throw new Exception("Unreadable record silently ignored.");
        Console.WriteLine("PASS shared Windows profile path, sandbox isolation and unreadable approval warning");
        File.WriteAllBytes(configPath,JsonSerializer.SerializeToUtf8Bytes(new{
            Hash=PhoneAccess.MakeHash(password),AllowNew=true,Devices=Array.Empty<PairedPhone>()
        }));
        using var admin=new Administration(false,directory);
        void CheckAccount(string expected){
            var current=admin.Phones.Local("list");
            var restored=new PhoneAccess(directory).Local("list");
            if(!current.Enabled||current.Username!=expected||!restored.Enabled||restored.Username!=expected)
                throw new Exception("Phone username did not persist.");
        }
        string StoredHash(){
            using var doc=JsonDocument.Parse(File.ReadAllBytes(configPath));
            return doc.RootElement.GetProperty("Hash").GetString()??throw new Exception("Missing phone password hash.");
        }
        void RejectUsername(string username){
            try{admin.Phones.Local("credentials "+username);}
            catch(ArgumentException){return;}
            throw new Exception("Invalid username accepted.");
        }
        await using var server=new RoomServer(41719,localTls:true,controls:admin);
        await server.StartAsync(true);
        string thumb=File.ReadAllText(Hub.Selector).Trim();
        HttpClient Client(X509Certificate2? device=null,int port=41719){
            var handler=new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,
                ServerCertificateCustomValidationCallback=(_,cert,_,_)=>cert?.Thumbprint==thumb};
            if(device!=null)handler.ClientCertificates.Add(device);
            return new HttpClient(handler){BaseAddress=new Uri($"https://127.0.0.1:{port}/"),Timeout=TimeSpan.FromSeconds(8)};
        }
        using var first=Phone();using var other=Phone();
        using var pc=Client();using var one=Client(first);using var two=Client(other);
        using var reader=Client(first);using var secondReader=Client(other);
        async Task<JsonElement> Call(HttpClient client,string path,int expected,object? data=null){
            using var response=data==null?await client.GetAsync(path):await client.PostAsJsonAsync(path,data);
            if((int)response.StatusCode!=expected)throw new Exception($"{path} expected {expected} got {(int)response.StatusCode}");
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        async Task Login(HttpClient client,string? username=null){
            client.DefaultRequestHeaders.Authorization=null;
            object body=username==null ? new{password,name="Test phone"} : new{username,password,name="Test phone"};
            var json=await Call(client,"admin/login",200,body);
            if(!json.GetProperty("ok").GetBoolean())throw new Exception("Phone login not confirmed.");
            client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",json.GetProperty("session").GetString());
        }
        Task<JsonElement> Cmd(string command)=>Call(one,"admin/command",200,new{command});
        async Task Monitor(HttpClient client,HttpMethod method,int expected){
            using var request=new HttpRequestMessage(method,WatchPath);
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead);
            if((int)response.StatusCode!=expected)
                throw new Exception($"{method} watch expected {expected} got {(int)response.StatusCode}");
            if(expected==200&&!(await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ok").GetBoolean())
                throw new Exception("Watch consent was not confirmed.");
        }
        async Task<JsonElement> CreateRoom(Feed feed){
            using var content=new StringContent("{\"game\":\"test\",\"name\":\"Local\",\"port\":22222,\"protocol\":\"tcp\"}",System.Text.Encoding.UTF8,"application/json");
            using var listing=await pc.PostAsync("v1/rooms",content);
            listing.EnsureSuccessStatusCode();
            await feed.Expect("rooms",rooms:1);
            return await listing.Content.ReadFromJsonAsync<JsonElement>();
        }
        async Task Handoff(Feed feed,bool confirmed){
            var created=await CreateRoom(feed);
            string path="v1/rooms/"+created.GetProperty("id").GetString()+"/";
            await Call(pc,path+"join",200,new{});
            using var close=new HttpRequestMessage(HttpMethod.Post,path+"close");
            close.Headers.Authorization=new AuthenticationHeaderValue("Bearer",created.GetProperty("token").GetString());
            if(confirmed)close.Headers.Add("X-3DS-Connection","direct");
            using var response=await pc.SendAsync(close);
            response.EnsureSuccessStatusCode();
            // A reservation alone must never announce a pair to a phone.
            await feed.Expect(confirmed?"direct":"rooms",confirmed?2:0);
        }
        async Task<Cursor> RelayEvents(Feed feed){
            var created=await CreateRoom(feed);
            string path="v1/rooms/"+created.GetProperty("id").GetString()+"/";
            using var timeout=new CancellationTokenSource(10000);
            Task Connect(ClientWebSocket peer,JsonElement auth){
                peer.Options.Proxy=null;
                peer.Options.RemoteCertificateValidationCallback=(_,cert,_,_)=>cert?.GetCertHashString()==thumb;
                peer.Options.SetRequestHeader("Authorization","Bearer "+auth.GetProperty("token").GetString());
                return peer.ConnectAsync(new Uri("wss://127.0.0.1:41719/"+path+"relay"),timeout.Token);
            }
            using var host=new ClientWebSocket();
            using var guest=new ClientWebSocket();
            await Connect(host,created);
            var cursor=await feed.Expect("joined",1,1);
            var joined=await Call(pc,path+"join",200,new{});
            await Connect(guest,joined);
            await Task.WhenAll(Ready(host,timeout.Token),Ready(guest,timeout.Token));
            await feed.Expect("joined",1,1);
            await feed.Expect("rooms",rooms:1,players:2);
            var rooms=(await Call(one,"admin/status",200)).GetProperty("stats");
            var health=rooms.GetProperty("health");
            if(health.GetProperty("score").GetInt32() is <0 or >100||
                health.GetProperty("memory").GetInt64()<=0||
                health.GetProperty("connections").EnumerateArray().Count(r=>r.GetProperty("event").GetString()=="Relay connected")<2)
                throw new Exception("Missing phone diagnostics.");
            var players=rooms.GetProperty("admin").GetProperty("players");
            if(players.GetArrayLength()!=2)throw new Exception("Relay pair missing from admin view.");
            var player=players[0].GetProperty("id").GetString();
            if((await Cmd("player "+player)).GetProperty("stats").GetProperty("rooms").GetArrayLength()!=0)
                throw new Exception("Kicked relay still listed.");
            await feed.Expect("left",2);
            return cursor;
        }
        await Call(pc,"admin/status",403);
        await Call(pc,"",503);
        await Call(one,"admin/login",403,new{password="invalid password for tests"});
        await Login(one);
        await Call(two,"admin/login",403,new{password});
        two.DefaultRequestHeaders.Authorization=one.DefaultRequestHeaders.Authorization;
        await Call(two,"admin/status",401);
        Console.WriteLine("PASS legacy password-only configuration and client, first device and key-bound session");
        string hash=PhoneAccess.MakeHash(password);
        admin.Phones.Local("credentials TestAdmin "+hash);
        CheckAccount("TestAdmin");
        if(StoredHash()!=hash)throw new Exception("Configured password hash was not saved.");
        await Call(one,"admin/status",401);
        one.DefaultRequestHeaders.Authorization=null;
        // A device name matching the account cannot supply the username.
        await Call(one,"admin/login",403,new{password,name="TestAdmin"});
        await Call(one,"admin/login",403,new{username="Different",password,name="TestAdmin"});
        await Login(one,"testADMIN");
        RejectUsername("");
        RejectUsername("invalid/name");
        RejectUsername(new string('a',33));
        CheckAccount("TestAdmin");
        var statusInfo=await Call(one,"admin/status",200);
        if(statusInfo.GetProperty("serverVersion").GetString()!=typeof(Program).Assembly.GetName().Version?.ToString(3))
            throw new InvalidOperationException("Unexpected server version");
        var settings=statusInfo.GetProperty("phoneSettings");
        if(settings.GetProperty("username").GetString()!="TestAdmin")throw new Exception("Phone status missing username.");
        Console.WriteLine("PASS configured username required, separate device name and case-insensitive login");
        await Monitor(pc,HttpMethod.Get,403);
        await Monitor(one,HttpMethod.Get,403);
        await Monitor(reader,HttpMethod.Post,401);
        await Monitor(two,HttpMethod.Post,401);
        await Monitor(one,HttpMethod.Post,200);
        await Monitor(secondReader,HttpMethod.Get,403);
        if(!new PhoneAccess(directory).CanMonitor(PhoneAccess.Key(first)))throw new Exception("Monitoring consent did not persist.");
        await Call(reader,"admin/status",401);
        await Call(reader,"admin/command",401,new{command="start"});
        await LockdownChecks(directory,thumb,first,Client,Login);
        var rule=new GamePolicy("check",2,4,3,9,false,true,false);
        await Call(reader,"admin/command",401,new{command=rule.Command()});
        await Call(one,"admin/command",400,new{command="game set check 2 9 0 0 1 1 1"});
        var configured=(await Cmd(rule.Command())).GetProperty("stats").GetProperty("gamePolicies");
        if(configured.GetArrayLength()!=1||configured[0].GetProperty("allowJoins").GetBoolean()||
           configured[0].GetProperty("maxPlayers").GetInt32()!=9||new GamePolicyStore(directory).Get("check",2)!=rule)return 51;
        if((await Cmd(GamePolicy.Delete("check",2))).GetProperty("stats").GetProperty("gamePolicies").GetArrayLength()!=0)return 52;
        Console.WriteLine("PASS authenticated phone game controls, validation and persistence while paused");
        using var feed=await Feed.Open(reader);
        await feed.Expect("status",live:false);
        var state=await Cmd("start");
        if(!state.GetProperty("live").GetBoolean())return 2;
        await feed.Expect("started");
        await Call(pc,"",200);
        var cursor=await RelayEvents(feed);
        using var replay=await Feed.Open(reader,cursor);
        await feed.Ended();
        await replay.Expect("joined",1,1);
        await replay.Expect("rooms",rooms:1,players:2);
        var end=await replay.Expect("left",2);
        await replay.Expect("status");
        using var fresh=await Feed.Open(reader,new Cursor(Guid.NewGuid().ToString("N"),0));
        await replay.Ended();
        if(await fresh.Expect("status")!=end)throw new Exception("Wrong epoch replayed stale events.");
        Console.WriteLine("PASS watch consent, certificate-only read access, two real WebSocket joins, paired kick, replacement and replay");
        await Handoff(fresh,false);
        await Handoff(fresh,true);
        Console.WriteLine("PASS watch distinguishes unconfirmed reservations from reported direct pairs");
        await Cmd("ban 192.0.2.43 60");
        await Cmd("unban 192.0.2.43");
        await Cmd("stop");
        await fresh.Expect("paused",live:false);
        await Call(pc,"",503);
        await Cmd("start");
        await fresh.Expect("started");
        var group=await Call(pc,"v2/rooms",200,new{game="network",version=1,name="Test",capacity=8});
        await fresh.Expect("joined",1,1,1);
        string groupId=group.GetProperty("id").GetString()!;
        for(int i=2;i<=8;i++){
            await Call(pc,"v2/rooms/"+groupId+"/join",200,new{game="network",version=1});
            await fresh.Expect("joined",1,1,i);
        }
        var groupStats=(await Call(one,"admin/status",200)).GetProperty("stats");
        var roomView=groupStats.GetProperty("rooms")[0];
        if(roomView.GetProperty("capacity").GetInt32()!=8||roomView.GetProperty("players").GetInt32()!=8||
            roomView.GetProperty("status").GetString()!="Relaying")throw new Exception("Incorrect v2 status");
        var guest=groupStats.GetProperty("admin").GetProperty("players").EnumerateArray().First(v=>v.GetProperty("role").GetString()=="Guest 7");
        await Cmd("player "+guest.GetProperty("id").GetString());
        await fresh.Expect("left",1,1,7);
        await Cmd("kick "+groupId);
        await fresh.Expect("left",7);
        Console.WriteLine("PASS phone 8/8 room, guest kick, room close and watch event counts");
        await Cmd("stop");
        await fresh.Expect("paused",live:false);
        Console.WriteLine("PASS TLS game access without client key, remote start, rooms, kick, ban, unban, pause and resume");
        await Call(one,"admin/logout",200,new{});
        await Call(one,"admin/status",401);
        await Monitor(one,HttpMethod.Post,401);
        using var signedOut=await Feed.Open(reader);
        await signedOut.Expect("status",live:false);
        await Monitor(reader,HttpMethod.Delete,200);
        await signedOut.Ended();
        await Monitor(reader,HttpMethod.Get,403);
        if(new PhoneAccess(directory).CanMonitor(PhoneAccess.Key(first)))throw new Exception("Monitoring opt-out did not persist.");
        Console.WriteLine("PASS paused watch, monitoring after logout, signed-out opt-out and stream closure");
        await Login(one,"TestAdmin");
        await Call(one,"admin/settings",403,new{password="a different long password",command="allow"});
        await Call(one,"admin/settings",200,new{password,command="allow"});
        await Login(two,"TESTADMIN");
        await Call(one,"admin/status",200);
        await Call(two,"admin/status",200);
        secondReader.DefaultRequestHeaders.Authorization=one.DefaultRequestHeaders.Authorization;
        await Monitor(secondReader,HttpMethod.Post,401);
        secondReader.DefaultRequestHeaders.Authorization=null;
        await Monitor(secondReader,HttpMethod.Get,403);
        await Monitor(one,HttpMethod.Post,200);
        admin.Phones.Local("credentials AnotherName");
        await Monitor(reader,HttpMethod.Get,403);
        CheckAccount("AnotherName");
        if(StoredHash()!=hash)throw new Exception("Username-only change replaced the password hash.");
        await Call(one,"admin/status",401);
        await Call(two,"admin/status",401);
        one.DefaultRequestHeaders.Authorization=null;
        await Call(one,"admin/login",403,new{username="TestAdmin",password,name="Test phone"});
        await Login(one,"AnotherName");
        await Login(two,"anothername");
        Console.WriteLine("PASS username change preserved the password and invalidated both sessions");
        var devices=admin.Phones.Local("list").Devices;
        await Monitor(two,HttpMethod.Post,200);
        using var revoked=await Feed.Open(secondReader);
        await revoked.Expect("status",live:false);
        await Call(one,"admin/settings",403,new{password,command="revoke "+devices[0].Id});
        await Call(one,"admin/settings",200,new{password,command="revoke "+devices[1].Id});
        await Call(two,"admin/status",401);
        await Monitor(secondReader,HttpMethod.Get,403);
        await Cmd("start");
        await revoked.Ended();
        await Cmd("stop");
        await Call(one,"admin/status",200);
        await Monitor(one,HttpMethod.Post,200);
        string replacement=password+"x";
        await Call(one,"admin/settings",200,new{password,command="password",replacement});
        await Monitor(reader,HttpMethod.Get,403);
        Console.WriteLine("PASS watch access revoked on account changes, device removal and password reset");
        await Call(one,"admin/status",401);
        CheckAccount("AnotherName");
        one.DefaultRequestHeaders.Authorization=null;
        await Call(one,"admin/login",403,new{username="AnotherName",password,name="Test phone"});
        await Call(one,"admin/login",403,new{password=replacement,name="AnotherName"});
        password=replacement;
        await Login(one,"AnotherName");
        await Call(one,"admin/status",200);
        admin.Phones.Local("disable");
        await Call(pc,"admin/status",404);
        Console.WriteLine("PASS logout, device revocation, password-only settings reauthentication, reset preserving username and disable");
        return 0;
    }
}
#endif


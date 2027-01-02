#if DEBUG
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

internal static partial class PhoneTests
{
    // Each pass constructs a new server and a new set of controls from the same isolated files.
    // Re-use the test phone key but log in again only after an actual server restart.
    static async Task LockdownChecks(string directory,string thumb,X509Certificate2 device,
        Func<X509Certificate2?,int,HttpClient> client,Func<HttpClient,string?,Task> login){
        const int port=41827;
        var store=Directory.CreateDirectory(Path.Combine(directory,"lockdown")).FullName;
        File.Copy(Path.Combine(directory,"phones.json"),Path.Combine(store,"phones.json"));
        static void Require(bool ok,string test){if(!ok)throw new Exception("Lockdown: "+test);}
        static async Task<JsonElement> Read(HttpResponseMessage response,int expected,string label){
            using(response){
                Require((int)response.StatusCode==expected,$"{label} expected {expected}, got {(int)response.StatusCode}");
                return await response.Content.ReadFromJsonAsync<JsonElement>();
            }
        }
        static void State(JsonElement status,bool live,bool locked,int rooms=0,int players=0){
            Require(status.GetProperty("live").GetBoolean()==live,"live flag");
            Require(status.GetProperty("lockdown").GetBoolean()==locked,"lockdown flag");
            Require(status.GetProperty("phoneCount").GetInt32()==1,"paired phone was lost");
            var stats=status.GetProperty("stats");
            Require(stats.GetProperty("rooms").GetArrayLength()==rooms,"unexpected room count");
            Require(stats.GetProperty("admin").GetProperty("players").GetArrayLength()==players,"unexpected player count");
        }
        for(int pass=0;pass<3;pass++){
            using var controls=new Administration(false,store);
            await using var server=new RoomServer(port,localTls:true,controls:controls);
            await server.StartAsync();
            using var phone=client(device,port);
            using var monitor=client(device,port);
            using var game=client(null,port);
            await login(phone,"TestAdmin");
            async Task<JsonElement> Status()=>await Read(await phone.GetAsync("admin/status"),200,"phone status");
            async Task<JsonElement> Command(string command,int expected=200,HttpClient? source=null)=>
                await Read(await (source??phone).PostAsJsonAsync("admin/command",new{command}),expected,command);
            async Task<JsonElement> Create(int expected){
                using var body=new StringContent("{\"game\":\"test01aaaaaaaaaaaaaaaaaaaaaaaaaa\",\"port\":28550,\"protocol\":\"tcp\",\"name\":\"Local\"}",Encoding.UTF8,"application/json");
                return await Read(await game.PostAsync("v1/rooms",body),expected,"v1 create");
            }
            async Task<JsonElement> Group(int expected)=>
                await Read(await game.PostAsJsonAsync("v2/rooms",new{game="trial",version=1,name="Group",capacity=8}),expected,"v2 create");
            async Task Blocked(){
                await Create(503);
                await Group(503);
                await Read(await game.GetAsync("v1/rooms?game=test"),503,"v1 list");
                await Read(await game.GetAsync("v2/rooms?game=trial&version=1"),503,"v2 list");
                await Command("start",400);
                await Command("restore",401,monitor);
                State(await Status(),false,true);
            }
            if(pass==2){
                State(await Status(),true,false);
                await Read(await game.GetAsync(""),200,"normal restart");
                Console.WriteLine("PASS explicit restore persists through the next restart");
                await Command("protection 1 high 5",401,monitor);
                await Command("protection 1 invalid 5",400);
                var saved=await Command("protection 1 high 5");
                var config=saved.GetProperty("stats").GetProperty("admin").GetProperty("protection");
                Require(config.GetProperty("enabled").GetBoolean()&&config.GetProperty("recovery").GetInt32()==5&&
                    config.GetProperty("sensitivity").GetString()=="high","phone protection settings");
                await Command("protection 1 normal 0");
                using var stream=await Feed.Open(monitor);
                await stream.Expect("status");
                long ticks=120000;
                controls.Protection.Ticks=()=>ticks;
                for(int i=0;i<3;i++){
                    for(int round=0;round<24;round++)
                        for(int source=1;source<=4;source++)server.ReportAttackSignal("192.0.2."+source);
                    server.ProtectionTick();
                    if(i==0){
                        await stream.Expect("attack",8);
                        await stream.Expect("tempban",4);
                    }
                    ticks+=10000;
                    server.ProtectionTick();
                }
                await stream.Expect("lockdown",live:false,lockdown:true);
                await stream.Expect("critical",288,live:false,lockdown:true);
                State(await Status(),false,true);
                await Blocked();
                State(await Command("restore"),true,false);
                await stream.Expect("started");
                Console.WriteLine("PASS authenticated sensitivity and timer, low, temporary ban, critical, phone recovery");
                continue;
            }
            if(pass==1){
                State(await Status(),false,true);
                using var watch=await Feed.Open(monitor);
                await watch.Expect("status",live:false,lockdown:true);
                await Blocked();
                State(await Command("restore"),true,false);
                await watch.Expect("started");
                await Read(await game.GetAsync(""),200,"reopened server");
                Console.WriteLine("PASS lockdown survives restart, authenticated phone can sign in and restore");
                continue;
            }
            State(await Status(),true,false);
            await Command("lockdown",401,monitor);
            var room=await Create(201);
            string path="v1/rooms/"+room.GetProperty("id").GetString()+"/";
            // Exercise the real authorization handler without presenting any credentials.
            // Reopening with the last cursor replays any unexpected alert before "status".
            async Task Denied(int attempts){
                for(int i=0;i<attempts;i++)
                    await Read(await game.PostAsync(path+"heartbeat",null),401,"missing game authorization");
            }
            Cursor before,after;
            using(var watch=await Feed.Open(monitor)){
                before=await watch.Expect("status",rooms:1);
                await Denied(7);
            }
            using(var watch=await Feed.Open(monitor,before)){
                await watch.Expect("status",rooms:1);
                await Denied(1);
                after=await watch.Expect("attack",8,rooms:1);
                await Denied(8);
            }
            using(var watch=await Feed.Open(monitor,after)){
                await watch.Expect("status",rooms:1);
            }
            State(await Status(),true,false,1,1);
            Console.WriteLine("PASS seven real HTTPS rejections stay quiet, eighth alerts once, repeated burst suppressed and authenticated status remains available");
            if(Environment.GetCommandLineArgs().Contains("--alert-window-check")){
                await Task.Delay(58000);
                await Denied(8);
                using var watch=await Feed.Open(monitor,after);
                await watch.Expect("status",rooms:1);
                await Task.Delay(2500);
                await Denied(8);
                await watch.Expect("attack",8,rooms:1);
                State(await Status(),true,false,1,1);
                Console.WriteLine("PASS cooldown suppresses another burst at 58s and permits a new alert after 60s");
            }
            await Command("lockdown",403,game);
            var joined=await Read(await game.PostAsync(path+"join",null),200,"v1 join");
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var ct=deadline.Token;
            async Task Connect(ClientWebSocket ws,JsonElement auth,string mode){
                ws.Options.Proxy=null;
                ws.Options.RemoteCertificateValidationCallback=(_,cert,_,_)=>cert?.GetCertHashString()==thumb;
                ws.Options.SetRequestHeader("Authorization","Bearer "+auth.GetProperty("token").GetString());
                ws.Options.SetRequestHeader("X-3DS-Session",mode);
                await ws.ConnectAsync(new Uri($"wss://127.0.0.1:{port}/"+path+"relay"),ct);
            }
            using var host=new ClientWebSocket();
            using var guest=new ClientWebSocket();
            await Connect(host,room,"v2");await Connect(guest,joined,"v2");
            await Task.WhenAll(Ready(host,ct,true),Ready(guest,ct,true));
            var group=await Group(200);
            string groupPath="v2/rooms/"+group.GetProperty("id").GetString()+"/";
            var member=await Read(await game.PostAsJsonAsync(groupPath+"join",new{game="trial",version=1}),200,"v2 join");
            async Task Poll(int code){
                using var req=new HttpRequestMessage(HttpMethod.Post,groupPath+"sync");
                req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",member.GetProperty("token").GetString());
                using var reply=await game.SendAsync(req);
                Require((int)reply.StatusCode==code,"v2 session expected "+code);
            }
            await Poll(200);
            State(await Status(),true,false,2,4);
            State(await Command("lockdown"),false,true);
            async Task CheckEnded(ClientWebSocket ws){
                var m=await ws.ReceiveAsync(new ArraySegment<byte>(new byte[64]),ct);
                Require(m.MessageType==WebSocketMessageType.Close&&m.CloseStatus==WebSocketCloseStatus.NormalClosure,"relay still open or offered recovery");
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"",ct);
            }
            await Task.WhenAll(CheckEnded(host),CheckEnded(guest));
            await Poll(503);
            await Blocked();
            State(await Command("restore"),true,false);
            await Poll(403);
            using var stale=new ClientWebSocket();
            try{await Connect(stale,room,"resume");throw new Exception("Restored stale relay");}
            catch(WebSocketException e)when(e.WebSocketErrorCode==WebSocketError.NotAWebSocket){}
            State(await Status(),true,false);
            await Create(201);
            await Group(200);
            State(await Command("stop"),false,false);
            Console.WriteLine("PASS emergency action drops v1/v2 players, blocks games, keeps phone login, rejects stale sessions and permits new matches after restore");
            using var paused=await Feed.Open(monitor);
            await paused.Expect("status",live:false);
            State(await Command("lockdown"),false,true);
            await paused.Expect("lockdown",live:false,lockdown:true);
            Console.WriteLine("PASS ordinary pause can enter persistent lockdown");
        }
    }
}
#endif

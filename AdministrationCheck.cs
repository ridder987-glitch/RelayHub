#if DEBUG
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
internal static class AdministrationCheck
{
    internal static async Task Run(){
        await GamePolicyCheck.Run();
        const int port=41718;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct=deadline.Token;
        using var admin=new Administration(false);
        await using var server=new RoomServer(port,controls:admin);
        await server.StartAsync();
        using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){
            BaseAddress=new Uri($"http://127.0.0.1:{port}/v1/rooms/")};
        static void Assert(bool ok,string name){if(!ok)throw new Exception(name);}
        async Task<JsonElement> Create(){
            var json=JsonSerializer.Serialize(new{game="demo",port=23480,name="Test",protocol="tcp"});
            using var content=new StringContent(json,System.Text.Encoding.UTF8,"application/json");
            using var response=await http.PostAsync("../rooms",content,ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        async Task<string> Join(string room){
            using var response=await http.PostAsync(room+"/join",null,ct);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("token").GetString()!;
        }
        var created=await Create();
        string id=created.GetProperty("id").GetString()!;
        await Join(id);
        var guest=server.Inspect().Admin!.Players.Single(p=>p.Role=="Guest");
        admin.Execute("player "+guest.Id,server);
        string valid=await Join(id);
        Assert(!server.KickPlayer(guest.Id),"stale guest kick");
        Assert(server.Inspect().Admin!.Players.Length==2,"new guest lost");
        Console.WriteLine("PASS reserved player kick and replacement protection");
        using var a=new ClientWebSocket();using var b=new ClientWebSocket();
        async Task Attach(ClientWebSocket socket,string token){
            socket.Options.Proxy=null;
            socket.Options.SetRequestHeader("Authorization","Bearer "+token);
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/v1/rooms/{id}/relay"),ct);
            var ready=await socket.ReceiveAsync(new ArraySegment<byte>(new byte[64]),ct);
            Assert(ready.MessageType==WebSocketMessageType.Text,"ready");
        }
        admin.Execute(new GamePolicy("demo",1,MaxPlayers:1,AllowJoins:false).Command(),server);
        await Task.WhenAll(Attach(a,created.GetProperty("token").GetString()!),Attach(b,valid));
        admin.Execute(GamePolicy.Delete("demo",1),server);
        await a.SendAsync(new ArraySegment<byte>(new byte[]{1,2,3}),WebSocketMessageType.Binary,true,ct);
        var payload=await b.ReceiveAsync(new ArraySegment<byte>(new byte[64]),ct);
        Assert(payload.Count==3,"payload");
        await Task.Delay(150,ct);
        var info=server.Inspect().Admin!;
        foreach(var player in info.Players){
            Console.WriteLine($"{player.Role} {player.State} ping {player.Ping} ms sent {player.Bytes}");
            Assert(player.Ping.HasValue&&player.Ping>=0&&player.Ping<500,"ping");
        }
        Assert(info.History.Daily[0].Joins==2&&info.History.Daily[0].Rooms==1&&info.History.Daily[0].Bytes==3,"stats");
        Assert(info.History.Daily[0] is {Relays:1,Direct:0,Peak:2,Unconfirmed:1,PingSamples:2},"relay metrics");
        server.SetTestIdle(600);
        await Task.Delay(2100,ct);
        Assert(server.Inspect().Rooms.Length==0&&server.Inspect().Events.Any(s=>s.Contains("Inactive relay")),"inactive relay");
        var health=server.Inspect().Health!;
        Assert(health.Connections.Count(c=>c.Event=="Relay connected")==2&&
            health.Connections.Count(c=>c.Event=="Inactive relay")==2&&
            health.Failures.Any(f=>f is {Cause:"Inactive relay",Count:1}),"relay session history");
        Assert(health.Upload.Sum()>0&&health.Download.Sum()>0&&health.Memory>0&&health.Cpu is >=0 and <=100,
            "process sample and payload counters");
        Console.WriteLine("PASS live CPU, working set, bidirectional rates, history and timeout causes");
        Console.WriteLine("PASS inactive relay removal and traffic counts");
        server.SetTestIdle(90000);
        async Task CloseReport(bool mark,bool join,bool guestAuth=false){
            var room=await Create();
            string key=room.GetProperty("id").GetString()!;
            string hostKey=room.GetProperty("token").GetString()!;
            string? otherKey=join?await Join(key):null;
            using var request=new HttpRequestMessage(HttpMethod.Post,key+"/close");
            request.Headers.Authorization=new("Bearer",guestAuth?otherKey:hostKey);
            if(mark)request.Headers.Add("X-3DS-Connection","direct");
            using var response=await http.SendAsync(request,ct);
            if(guestAuth){
                Assert(response.StatusCode==HttpStatusCode.NotFound,"guest direct report");
                server.Kick(key);
            }else response.EnsureSuccessStatusCode();
        }
        await CloseReport(true,false);
        await CloseReport(true,true,true);
        await CloseReport(false,true);
        await CloseReport(true,true);
        Assert(server.Inspect().Admin!.History.Daily[0] is {Relays:1,Direct:1,Unconfirmed:3,Peak:2},"direct report accounting");
        Assert(server.Inspect().Health!.Connections.Count(c=>c.Event=="Direct handoff reported")==2,"direct handoff log");
        Console.WriteLine("PASS authenticated direct report, unmarked close and invalid reports");
        // A graceful close should never be counted against either endpoint.
        // Then reset the guest three times. Only the guest gets a drop record.
        for(int run=0;run<4;run++){
            var entry=await Create();
            id=entry.GetProperty("id").GetString()!;
            var guestKey=await Join(id);
            using var hostSocket=new ClientWebSocket();
            using var guestSocket=new ClientWebSocket();
            await Task.WhenAll(Attach(hostSocket,entry.GetProperty("token").GetString()!),Attach(guestSocket,guestKey));
            if(run==0)await guestSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"Done",ct);
            else guestSocket.Abort();
            while(server.Inspect().Rooms.Length>0)await Task.Delay(20,ct);
            var state=server.Inspect().Health!;
            var last=state.Connections.Take(2).ToArray();
            Assert(last.Any(r=>r.Role=="Host"&&r.Event=="Peer session ended"),"peer blamed");
            Assert(last.Any(r=>r.Role=="Guest"&&r.Event==(run==0?"Disconnected":"Unexpected disconnect")),"termination classification");
            Assert(state.Alerts.Any(s=>s.Contains("3 network drops"))==(run==3),"unexpected drop threshold");
        }
        Console.WriteLine("PASS real sockets, normal close excluded and third guest reset flagged without blaming host");
        await Create();
        admin.Execute("ban 127.0.0.1 60",server);
        Assert(server.Inspect().Rooms.Length==0,"ban did not close room");
        using var blocked=await http.GetAsync("/",ct);
        Assert(blocked.StatusCode==HttpStatusCode.Forbidden,"ban");
        admin.Execute("unban 127.0.0.1",server);
        using var allowed=await http.GetAsync("/",ct);
        Assert(allowed.IsSuccessStatusCode,"unban");
        Console.WriteLine("PASS IP ban disconnect, access denied and unban");
        bool limited=false;
        for(int i=0;i<80;i++){
            using var response=await http.GetAsync("/",ct);
            if(response.StatusCode==HttpStatusCode.TooManyRequests){limited=true;break;}
        }
        Assert(limited && server.Inspect().Admin!.Alerts.Any(s=>s.Contains("burst")),"throttle");
        Console.WriteLine("PASS HTTP throttling and activity record");
    }
}
#endif


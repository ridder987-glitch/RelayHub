#if DEBUG
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Net.Security;
using System.Text.Json;
using System.Text;

internal sealed partial class RoomServer {
    internal static async Task<int> CheckRecovery(bool waitForExpiry){
        const int port=43911;
        static void Check(bool ok,string where){if(!ok)throw new Exception(where);}
        Check(Hub.Provision(["--host","127.0.0.1","--port",port.ToString()])==0,"local test setup");
        using var leaf=ManagedCertificate.Read();
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(95));
        var ct=limit.Token;
        await using var srv=new RoomServer(port,localTls:true);
        await srv.StartAsync();
        RemoteCertificateValidationCallback pinned=(_,certificate,_,errors)=>
            certificate!=null && certificate.Equals(leaf) && (errors&~SslPolicyErrors.RemoteCertificateChainErrors)==0;
        using var http=new HttpClient(new HttpClientHandler{UseProxy=false,
            ServerCertificateCustomValidationCallback=(s,c,ch,e)=>pinned(s,c,ch,e)}){BaseAddress=new Uri($"https://127.0.0.1:{port}")};
        async Task<ClientWebSocket> Open(string id,string token,string? mode,bool deny=false){
            var s=new ClientWebSocket();
            s.Options.Proxy=null;
            s.Options.RemoteCertificateValidationCallback=pinned;
            s.Options.SetRequestHeader("Authorization","Bearer "+token);
            if(mode!=null)s.Options.SetRequestHeader("X-3DS-Session",mode);
            s.Options.SetRequestHeader("X-RelayHub-Fields","{\"map\":7}");
            try{await s.ConnectAsync(new Uri($"wss://127.0.0.1:{port}/v1/rooms/{id}/relay"),ct);}
            catch(WebSocketException e)when(deny&&e.WebSocketErrorCode==WebSocketError.NotAWebSocket){return s;}
            Check(!deny,"duplicate or unauthorized role");
            return s;
        }
        async Task Exchange(ClientWebSocket h,ClientWebSocket g,bool extended,bool hidden){
            byte[] buf=new byte[4096];
            foreach(var p in new[]{h,g}){
                var msg=await p.ReceiveAsync(new ArraySegment<byte>(buf),ct);
                var ready=JsonSerializer.Deserialize<JsonElement>(buf.AsSpan(0,msg.Count));
                Check(msg.MessageType==WebSocketMessageType.Text&&ready.GetProperty("event").GetString()=="ready","ready");
                Check(ready.TryGetProperty("resume",out var v)&&v.GetBoolean()?extended:!extended,"resume negotiation");
                Check(ready.TryGetProperty("fields",out _)==(extended&&!hidden&&p==h),"host only fields");
            }
            if(extended&&!hidden)
                await h.SendAsync("{\"event\":\"fields\",\"fields\":{\"map\":8}}"u8.ToArray(),WebSocketMessageType.Text,true,ct);
            foreach(var length in new[]{1,5,512,4096}){
                var packet=new byte[length];Random.Shared.NextBytes(packet);
                await h.SendAsync(packet,WebSocketMessageType.Binary,true,ct);
                var msg=await g.ReceiveAsync(new ArraySegment<byte>(buf),ct);
                Check(msg.EndOfMessage&&msg.MessageType==WebSocketMessageType.Binary&&msg.Count==length&&
                    packet.AsSpan().SequenceEqual(buf.AsSpan(0,length)),"ordered binary");
            }
        }
        const string game="practice";
        async Task Pair(bool hidden,bool mixed,bool expire=false){
            using var create=new StringContent(JsonSerializer.Serialize(new{game,name="Trial",port=39999,protocol="udp",@private=hidden}),Encoding.UTF8,"application/json");
            using var res=await http.PostAsync("/v1/rooms",create,ct);
            var r=await res.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>(ct);
            string id=r.GetProperty("id").GetString()!,host=r.GetProperty("token").GetString()!;
            string join=hidden?r.GetProperty("code").GetString()!:id;
            using var response=await http.PostAsync($"/v1/rooms/{join}/join",null,ct);
            string guest=(await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("token").GetString()!;
            using var h=await Open(id,host,"v2");
            using var g=await Open(id,guest,mixed?null:"v2");
            await Exchange(h,g,!mixed,hidden);
            var view=srv.Inspect().Rooms.Single();
            Check(hidden?view.Fields==null:view.Fields!["map"]==(mixed?7:8),"snapshot");
            h.Abort();
            var end=await g.ReceiveAsync(new ArraySegment<byte>(new byte[64]),ct);
            Check((int?)end.CloseStatus==(mixed?1000:4001),"close status");
            if(mixed)return;
            Check(srv.Inspect().Rooms.Single().Status=="Reconnecting","still held");
            using var bad=await Open(id,"invalid","resume",true);
            using var replacement=await Open(id,guest,"resume");
            using var duplicate=await Open(id,guest,"resume",true);
            if(expire){
                await Task.Delay(61000,ct);
                Check(srv.Inspect().Rooms.Length==0,"deadline");
                using var late=await Open(id,host,"resume",true);
                return;
            }
            using var h2=await Open(id,host,"resume");
            await Exchange(h2,replacement,true,hidden);
            replacement.Abort();
            Check((int?)(await h2.ReceiveAsync(new ArraySegment<byte>(new byte[64]),ct)).CloseStatus==4001,"second outage");
            using var h3=await Open(id,host,"resume");
            using var g3=await Open(id,guest,"resume");
            await Exchange(h3,g3,true,hidden);
            if(hidden)srv.Kick(id);
            else await h3.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"",ct);
            Check((await g3.ReceiveAsync(new ArraySegment<byte>(new byte[64]),ct)).CloseStatus==WebSocketCloseStatus.NormalClosure,"clean end");
            Check(srv.Inspect().Rooms.Length==0,"slot released");
        }
        await Pair(false,false);
        await Task.Delay(1100,ct);
        await Pair(true,false);
        await Task.Delay(1100,ct);
        await Pair(false,true);
        var day=srv.Inspect().Admin!.History.Daily.First();
        Check(day.Relays==3&&day.Joins==3&&day.Peak==2&&srv.online==0,"no duplicate history");
        Console.WriteLine("PASS public and private WSS, mixed fallback, metadata, both recovery orders, repeated break, duplicate and bad tokens, history, kick and clean exit");
        if(waitForExpiry){
            await Task.Delay(1100,ct);
            await Pair(false,false,true);
            Console.WriteLine("PASS one-sided recovery expires and old credentials fail");
        }
        return 0;
    }
}
#endif

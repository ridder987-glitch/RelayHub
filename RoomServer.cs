using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

internal sealed record RoomView(string Id,string Game,string Name,string Mode,string Status,int Players,int Seconds,long Bytes){public int Capacity {get;init;}=2;public int Version {get;init;}=1;}
internal sealed record Snapshot(RoomView[] Rooms,long Bytes,long Packets,int Joins,string[] Events){
    public GamePolicy[] GamePolicies {get;init;}=[];
    public AdminView? Admin {get;init;}
    public HealthView? Health {get;init;}
}
internal sealed partial class RoomServer : IAsyncDisposable
{
    private sealed record Creation(string Game,string Name,int Port,string Protocol,bool Private=false);
    private sealed class Room(Creation info,string address,string? code)
    {
        public readonly string Id=Guid.NewGuid().ToString("N"), Host=Secret(), Ip=address;
        public readonly Creation Info=info;
        public readonly string? Code=code;
        public readonly long Born=Now;
        public long Expires=Now+120000, Reserved, Bytes;
        public long NextSample;
        public string? Guest;
        public readonly PlayerLink Owner=new(address);
        public PlayerLink? Visitor;
        public bool Hosting, Visiting;
        public int Connected;
        public bool Paired=>Hosting && Visiting && Ready.Task.IsCompletedSuccessfully;
        public bool Available=>!Visiting && Reserved<=Now;
        public readonly CancellationTokenSource End=new();
        public readonly TaskCompletionSource<WebSocket> A=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<WebSocket> B=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ReadyCount;
    }
    private static long Now=>Environment.TickCount64;
    private static string Secret()=>Guid.NewGuid().ToString("D");
    private static readonly JsonSerializerOptions Input=new(JsonSerializerDefaults.Web){NumberHandling=System.Text.Json.Serialization.JsonNumberHandling.Strict};
    private static bool Tag(string? s)=>s!=null && Regex.IsMatch(s,@"\A[a-z0-9_-]{1,32}\z");
    private readonly object gate=new();
    private readonly Dictionary<string,Room> rooms=new();
    private readonly Administration admin;
    private readonly bool ownsAdmin;
    private History history;
    private int online;
    private Security Policy=>admin.Policy;
    private RelayHealth Health=>admin.Health;
    private static readonly byte[] ReadyFrame="{\"event\":\"ready\"}"u8.ToArray();
    private int idleMs=90000;
#if DEBUG
    internal void SetTestIdle(int milliseconds)=>idleMs=milliseconds;
#endif
    private readonly Queue<string> events=new();
    private long bytes,packets;
    private int joins;
    private WebApplication? app;
    private ManagedCertificate? certificates;
    private System.Threading.Timer? sweep;
    private volatile bool stopping=true;
    public const int DefaultPort=41648;
    public int Port {get;}
    public bool External {get;}
    public bool Tls {get;}
    public RoomServer(int port=DefaultPort,bool external=false,bool localTls=false,Administration? controls=null){
        Port=port;External=external;Tls=external||localTls;
        ownsAdmin=controls==null;
        admin=controls??new Administration(external);
        history=new History(admin.DirectoryName);
    }

    public async Task StartAsync(bool paused=false)
    {
        var b=WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args=[], ContentRootPath=AppContext.BaseDirectory });
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k=>{
            k.AddServerHeader=false;
            k.Limits.MaxRequestBodySize=4096;
            k.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(10);
            k.Limits.MaxRequestHeadersTotalSize=8192;
            k.Limits.MaxConcurrentConnections=512;
            k.Limits.MaxConcurrentUpgradedConnections=512;
            k.Listen(External?IPAddress.Any:IPAddress.Loopback,Port,endpoint=>{
                if(!Tls)return;
                string file=Path.Combine(AppContext.BaseDirectory,"server.pem");
                string selector=Hub.Selector;
                if(!File.Exists(file) && File.Exists(selector)){
                    certificates=ManagedCertificate.Open(Record);
                    endpoint.UseHttps(options=>{
                        options.ServerCertificateSelector=(_,_)=>certificates.Current;
                        ConfigurePhones(options);
                    });
                    return;
                }
                using var pair=X509Certificate2.CreateFromPemFile(file,Path.ChangeExtension(file,"key"));
                if(DateTime.Now<pair.NotBefore || DateTime.Now>=pair.NotAfter)
                    throw new InvalidOperationException("The TLS certificate is outside its validity period.");
                var chain=new X509Certificate2Collection();
                chain.ImportFromPemFile(file);
                chain.Remove(pair);
                endpoint.UseHttps(opts=>{
                    opts.ServerCertificate=X509CertificateLoader.LoadPkcs12(pair.Export(X509ContentType.Pfx),null,
                        X509KeyStorageFlags.UserKeySet);
                    opts.ServerCertificateChain=chain;
                    ConfigurePhones(opts);
                });
            });
        });
        app=b.Build();
        app.UseWebSockets(new WebSocketOptions {KeepAliveInterval=TimeSpan.FromSeconds(20)});
        app.Run(Handle);
        await app.StartAsync();
        if(!paused)SetHosting(true);
        sweep=new(_=>{
            lock(gate){
                Sweep();
                long now=Now;
                foreach(var room in rooms.Values)
                    if(room.Paired && now>=room.NextSample)Sample(room);
            }
        },null,1000,1000);
    }
    internal void Record(string message){lock(gate)Log(message);}
    private void Log(string message){
        if(events.Count>=60)events.Dequeue();
        events.Enqueue($"{DateTime.Now:HH:mm:ss}    {message}");
    }
    private void Sample(Room room){
        room.NextSample=Now+5000;
        void Read(PlayerLink p,string role){
            var ms=p.Ping(true);
            Health.Ping(p,role,ms);
            if(ms.HasValue)history.Ping(ms.Value);
        }
        Read(room.Owner,"Host");
        if(room.Visitor!=null)Read(room.Visitor,"Guest");
    }
    private bool Remove(Room r,string why,bool reportedDirect=false,PlayerLink? origin=null,bool failure=false,bool keepPresence=false){
        if(!rooms.Remove(r.Id))return false;
        long now=Now;
        bool direct=false;
        if(r.Paired){
            online-=2;
            history.Online(online);
        }else if(r.Guest!=null){
            if(reportedDirect && !r.Visiting && now<r.Reserved && now<r.Expires){
                history.Direct();why="Direct handoff reported";
                direct=true;
            }else history.Unconfirmed();
        }
        bool retained=direct&&keepPresence&&r.Code==null;
        if(retained)presences.Add(r.Id,new Presence(Row(r,2),r.Host,r.Ip,r.Info.Port,now+LeaseMs));
        if(failure)Health.Failure(why,why=="Unexpected disconnect"?origin?.Ip:null);
        string End(PlayerLink player)=>origin!=null&&origin!=player?"Peer session ended":why;
        Health.Connection(r.Owner,r.Info.Name,"Host",End(r.Owner),true);
        if(r.Visitor!=null)Health.Connection(r.Visitor,r.Info.Name,"Guest",End(r.Visitor),true);
        Log($"{r.Info.Name}   /   {why}");
        PublishWatch(direct?"direct":r.Connected>0?"left":"rooms",direct?2:r.Connected);
        _=r.End.CancelAsync();
        return retained;
    }
    public void Kick(string id){
        lock(gate){
            if(rooms.TryGetValue(id,out var room))Remove(room,"Closed by operator");
            else if(groups.TryGetValue(id,out var group))DropGroup(group,"Closed by operator");else presences.Remove(id);
        }
    }
    private void DropGuest(Room room,string reason){
        if(room.Guest!=null)history.Unconfirmed();
        if(room.Visitor!=null)Health.Connection(room.Visitor,room.Info.Name,"Guest",reason,true);
        room.Guest=null;room.Visitor=null;room.Reserved=0;
    }
    internal bool KickPlayer(string id){
        lock(gate){
            var room=rooms.Values.FirstOrDefault(r=>r.Owner.Id==id||r.Visitor?.Id==id);
            if(room==null)return DropMember(id);
            bool guest=room.Visitor?.Id==id;
            Policy.Report(guest?room.Visitor!.Ip:room.Owner.Ip,"Operator kick");
            if(guest&&!room.Visiting){DropGuest(room,"Guest kicked");Log("Guest reservation cancelled");}
            else Remove(room,guest?"Guest kicked":"Host kicked");
            return true;
        }
    }
    internal void Disconnect(string ip){
        lock(gate){
            foreach(var r in rooms.Values.ToArray()){
                if(r.Ip==ip || r.Owner.Ip==ip || r.Visitor?.Ip==ip&&r.Visiting)Remove(r,"IP banned");
                else if(r.Visitor?.Ip==ip)DropGuest(r,"IP banned");
            }
            RemoveGroups(ip);
            foreach(var entry in presences)if(entry.Value.HostIp==ip)presences.Remove(entry.Key);
        }
    }
    private void Sweep(){
        long now=Now;
        ExpireGroups();
        foreach(var entry in presences)if(entry.Value.Expires<=now)presences.Remove(entry.Key);
        foreach(var r in rooms.Values.ToArray()){
            if(r.Paired){
                if(now-Interlocked.Read(ref r.Owner.LastData)>=idleMs ||
                   r.Visitor!=null && now-Interlocked.Read(ref r.Visitor.LastData)>=idleMs)
                    Remove(r,"Inactive relay",failure:true);
                continue;
            }
            if(now>=r.Expires)Remove(r,"Host expired",failure:r.Hosting||r.Visiting);
            else if(r.Guest!=null && now>=r.Reserved){
                if(r.Visiting)Remove(r,"Relay timeout",failure:true);
                else {Health.Failure("Reservation expired");DropGuest(r,"Reservation expired");}
            }
        }
    }
    public Snapshot Inspect(){
        if(stopping)return admin.Stopped();
        Snapshot view;
        List<PlayerView> players=new();
        lock(gate){
        foreach(var r in rooms.Values){
            players.Add(r.Owner.View(r.Info.Name,"Host",r.Paired?"Relaying":r.Hosting?"Waiting":"Listed"));
            if(r.Visitor!=null)players.Add(r.Visitor.View(r.Info.Name,"Guest",r.Paired?"Relaying":r.Visiting?"Waiting":"Reserved"));
        }
        GroupPlayers(players);
        view=new(rooms.Values.Select(r=>new RoomView(r.Id,r.Info.Game,r.Info.Name,
            (r.Code==null?"Public":"Private")+" / "+r.Info.Protocol.ToUpperInvariant(),
            r.Paired?"Relaying":r.Visiting?"Awaiting host":!r.Available?"Reserved":r.Hosting?"Relay ready":"Open",
            r.Paired?2:1,(int)((Now-r.Born)/1000),Interlocked.Read(ref r.Bytes))).Concat(GroupRows()).ToArray(),
            Interlocked.Read(ref bytes),Interlocked.Read(ref packets),joins,events.Reverse().ToArray());
        }
        return view with {GamePolicies=admin.Games.List(),Admin=admin.Read(players.ToArray(),history),Health=Health.Read(true)};
    }
    private static Task Reply(HttpContext c,int status,object body){
        c.Response.StatusCode=status;
        return c.Response.WriteAsJsonAsync(body);
    }
    private static Task Error(HttpContext c,int status,string error)=>Reply(c,status,new {error});
    private async Task Handle(HttpContext c){
        var req=c.Request;
        c.Response.Headers.CacheControl="no-store";
        var ip=c.Connection.RemoteIpAddress!.ToString();
        string path=req.Path.Value??"";
        if(path.StartsWith("/admin/",StringComparison.Ordinal)){
            await PhoneRequest(c,ip,path);
            return;
        }
        if(stopping){await Error(c,503,"hosting_stopped");return;}
        int denied=Policy.Check(ip,req.Method,path);
        if(denied!=0){
            if(path.StartsWith("/v1/rooms",StringComparison.Ordinal)||path.StartsWith("/v2/rooms",StringComparison.Ordinal))Health.Failure(denied==403?"Blocked address":"Rate limited");
            await Error(c,denied,denied==403?"forbidden":"busy");return;
        }
        if(!External && req.Host.Host is not ("127.0.0.1" or "localhost")){
            await Error(c,403,"host_rejected");return;
        }
        if(req.Headers.ContainsKey("Origin")){Policy.Report(ip,"Browser origin rejected");await Error(c,403,"native_clients_only");return;}
        if(path.StartsWith("/v2/")){await GroupRequest(c,ip,path);return;}
        if(path=="/" && req.Method=="GET"){
            await Reply(c,200,new {service="3DS matchmaking",version=1,relay=true,versions=new[]{1,2},maxPlayers=8});return;
        }
        if(path=="/v1/rooms" && req.Method=="GET"){
            string game=req.Query["game"].ToString();
            if(!Tag(game)){await Error(c,400,"game");return;}
            await Reply(c,200,DirectoryResponse(game,WantsOccupancy(req)));return;
        }
        if(path=="/v1/rooms" && req.Method=="POST"){
            if(!req.HasJsonContentType()){await Error(c,415,"json_required");return;}
            if(req.ContentLength==null || req.ContentLength>512){await Error(c,413,"size");return;}
            Creation? data;
            try{data=await req.ReadFromJsonAsync<Creation>(Input);}
            catch(InvalidOperationException){await Error(c,415,"charset");return;}
            catch(JsonException){await Error(c,400,"json");return;}
            catch(Microsoft.AspNetCore.Http.BadHttpRequestException){await Error(c,413,"size");return;}
            if(data==null||!Tag(data.Game)||string.IsNullOrWhiteSpace(data.Name)||
               !Regex.IsMatch(data.Name,@"\A[A-Za-z0-9 _.-]{1,24}\z")||data.Port is <1024 or >65535||
               data.Protocol is not ("udp" or "tcp")){
                Health.Failure("Invalid room data");Policy.Report(ip,"Invalid room data");await Error(c,400,"invalid_room");return;
            }
            Room? created=null;
            lock(gate){
                Sweep();
                if(!stopping && !Policy.IsBanned(ip) && CanHost(ip,data) && Admit(data.Game,1,true,data.Private)){
                    string? code=null;
                    if(data.Private)do{
                        code=RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789",8);
                    }while(rooms.Values.Any(r=>r.Code==code));
                    created=new(data with{Name=data.Name.Trim()},ip,code);
                    rooms.Add(created.Id,created);
                    Health.Connection(created.Owner,created.Info.Name,"Host","Room listed");
                    PublishWatch("rooms");
                    history.RoomCreated();
                    Log($"{created.Info.Name}   /   Room opened");
                }
            }
            if(created==null){Health.Failure("Duplicate room or limit");await Error(c,409,"already_hosting_or_limit");return;}
            await Reply(c,201,new {id=created.Id,token=created.Host,heartbeatSeconds=45,code=created.Code});return;
        }
        var parts=path.Split('/');
        if(parts.Length!=5||parts[1]!="v1"||parts[2]!="rooms"){await Error(c,404,"not_found");return;}
        string id=parts[3],op=parts[4];
        string auth=req.Headers.Authorization.ToString();
        string token=auth.StartsWith("Bearer ",StringComparison.Ordinal)?auth.Substring(7):"";
        if(op=="relay"&&c.WebSockets.IsWebSocketRequest){await Relay(c,id,token);return;}
        if(op=="relay"){Health.Failure("Invalid WebSocket upgrade");await Error(c,400,"upgrade_required");return;}
        if(req.Method!="POST"||op is not ("join" or "heartbeat" or "close")){await Error(c,404,"not_found");return;}
        int status=200;object result=new {ok=true};
        bool extended=WantsOccupancy(req);
        bool report=string.Equals(req.Headers["X-3DS-Connection"].ToString(),"direct",StringComparison.OrdinalIgnoreCase);
        bool hasBody=c.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody==true;
        bool deniedToken=false;
        lock(gate){
            Sweep();
            rooms.TryGetValue(id,out var room);
            if(stopping||Policy.IsBanned(ip)){status=403;result=new {error="forbidden"};}
            else if(op=="join"){
                if(id.Length==8)room=rooms.Values.FirstOrDefault(r=>r.Code==id.ToUpperInvariant());
                else if(room?.Code!=null)room=null;
                if(room==null||!room.Available||!Admit(room.Info.Game,1,false)){status=409;result=new {error="unavailable"};}
                else {
                    room.Reserved=Now+20000;room.Guest=Secret();joins++;
                    room.Visitor=new PlayerLink(ip);history.Joined();
                    Health.Connection(room.Visitor,room.Info.Name,"Guest","Reserved");
                    result=new {id=room.Id,ip=room.Ip,port=room.Info.Port,protocol=room.Info.Protocol,token=room.Guest};
                    Log($"{room.Info.Name}   /   Guest reserved");
                }
            }else if(token.Length==0){status=401;result=new {error="unauthorized"};}
            else if(room==null&&presences.TryGetValue(id,out var presence)&&presence.Expires>Now&&presence.HostToken==token){
                if(hasBody){status=400;result=new {error="empty_body_required"};}
                else if(op=="heartbeat")presence.Expires=Now+LeaseMs;
                else if(extended&&report)result=new {ok=true,presence=true};
                else if(req.Headers.ContainsKey("X-3DS-Connection")||req.Headers.ContainsKey("X-3DS-Occupancy")){
                    status=400;result=new {error="unexpected_headers"};
                }else presences.Remove(id);
            }
            else if(room==null||room.Host!=token){deniedToken=room!=null;status=404;result=new {error="missing_or_denied"};}
            else if(op=="close"){
                if(extended&&hasBody){status=400;result=new {error="empty_body_required"};}
                else if(Remove(room,"Host closed",report,keepPresence:extended))result=new {ok=true,presence=true};
            }
            else room.Expires=Now+LeaseMs;
        }
        if(status==401||deniedToken)Policy.Report(ip,"Rejected host token");
        if(status!=200)Health.Failure(status==409?"Room unavailable":status==403?"Blocked or paused":"Host access denied");
        await Reply(c,status,result);
    }

    private async Task Relay(HttpContext c,string id,string token){
        string ip=c.Connection.RemoteIpAddress!.ToString();
        Room? room;
        bool host=false;
        int error=0;
        lock(gate){
            Sweep();
            if(!rooms.TryGetValue(id,out room)||token.Length==0||stopping||Policy.IsBanned(ip))error=403;
            else if(token==room.Host){
                if(room.Hosting)error=409;
                else {room.Hosting=host=true;room.Owner.Attach(c);}
            }else if(token==room.Guest&&Now<room.Reserved){
                if(room.Visiting)error=409;
                else {room.Visiting=true;room.Visitor!.Attach(c);}
            }else error=403;
        }
        if(error!=0||room==null){
            Health.Failure(error==409?"Duplicate relay":"Relay access denied");
            Policy.Report(ip,"Relay access denied");await Error(c,error,"relay_denied");return;
        }
        var player=host?room.Owner:room.Visitor!;
        using var life=CancellationTokenSource.CreateLinkedTokenSource(room.End.Token,c.RequestAborted);
        var ct=life.Token;
        string reason="Upgrade failed";
        bool failed=true;
        var sessionHistory=history;
        try{
            using var socket=await c.WebSockets.AcceptWebSocketAsync();
            lock(gate){
                if(!rooms.ContainsKey(room.Id))return;
                room.Connected++;
                Health.Connection(player,room.Info.Name,host?"Host":"Guest","Relay connected");
                PublishWatch("joined",1);
            }
            (host?room.A:room.B).TrySetResult(socket);
            var partner=(host?room.B:room.A).Task;
            var buf=new byte[4097];
            reason="Unexpected disconnect";
            // Read while waiting to detect a disconnected host. Clients must
            // wait for ready before sending any gameplay bytes.
            var first=socket.ReceiveAsync(buf.AsMemory(),ct).AsTask();
            if(await Task.WhenAny(partner,first)!=partner){
                if((await first).MessageType==WebSocketMessageType.Close){reason="Disconnected";failed=false;}
                else reason="Data before ready";
                return;
            }
            reason="Handshake timeout";
            life.CancelAfter(5000);
            var peer=await partner;
            await socket.SendAsync(ReadyFrame.AsMemory(),WebSocketMessageType.Text,true,ct);
            if(Interlocked.Increment(ref room.ReadyCount)==2){
                lock(gate){
                    if(!rooms.ContainsKey(room.Id))return;
                    room.Owner.LastData=room.Visitor!.LastData=Now;
                    room.Ready.TrySetResult();
                    online+=2;
                    history.Relay();
                    history.Online(online);
                    PublishWatch("rooms");
                    Sample(room);
                    Log($"{room.Info.Name}   /   Relay connected");
                }
            }
            await room.Ready.Task.WaitAsync(ct);
            life.CancelAfter(Timeout.Infinite);
            long window=Now;int count=0;
            for(;;){
                int len=0;ValueWebSocketReceiveResult msg;
                reason="Unexpected disconnect";
                do{
                    if(first!=null){msg=await first;first=null;}
                    else msg=await socket.ReceiveAsync(buf.AsMemory(len),ct);
                    if(msg.MessageType!=WebSocketMessageType.Binary){
                        if(msg.MessageType==WebSocketMessageType.Text){reason="Invalid relay frame";Policy.Report(ip,reason);}
                        else if(socket.CloseStatus is null or WebSocketCloseStatus.NormalClosure or WebSocketCloseStatus.Empty or WebSocketCloseStatus.EndpointUnavailable){
                            reason="Disconnected";failed=false;
                        }
                        return;
                    }
                    len+=msg.Count;
                    if(len>4096){reason="Oversized relay frame";Policy.Report(ip,reason);return;}
                    long now=Now;
                    if(now-window>=1000){window=now;count=0;}
                    if(++count>180){reason="Relay flood limit";Policy.Report(ip,reason);return;}
                }while(!msg.EndOfMessage);
                if(len==0){reason="Empty relay frame";Policy.Report(ip,reason);return;}
                Interlocked.Exchange(ref player.LastData,Now);
                Health.Received(len);
                reason="Relay I/O error";
                var write=peer.SendAsync(buf.AsMemory(0,len),WebSocketMessageType.Binary,true,ct);
                // The sweep owns receive inactivity. Arm a deadline only when
                // the socket actually needs to wait for a send to complete.
                if(!write.IsCompleted){
                    life.CancelAfter(5000);
                    await write;
                    life.CancelAfter(Timeout.Infinite);
                }else write.GetAwaiter().GetResult();
                Health.Sent(len);
                Interlocked.Add(ref room.Bytes,len);
                Interlocked.Add(ref bytes,len);
                Interlocked.Add(ref player.Bytes,len);
                sessionHistory.Relayed(len);
                Interlocked.Increment(ref packets);
            }
        }catch(Exception ex)when(ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException){
            if(reason=="Relay I/O error"&&ex is OperationCanceledException&&!c.RequestAborted.IsCancellationRequested)
                reason="Send timeout";
            else if(reason=="Handshake timeout"&&ex is not OperationCanceledException)reason="Relay I/O error";
        }
        finally{lock(gate)Remove(room,reason,origin:reason is "Relay I/O error" or "Send timeout"?null:player,failure:failed);}
    }
    public async ValueTask DisposeAsync(){
        try{
        sweep?.Dispose();
        lock(gate){
            disposing=true;stopping=true;
            presences.Clear();RemoveGroups(null);
            foreach(var r in rooms.Values.ToArray())Remove(r,"Server stopped");
            foreach(var stream in watches.Values)stream.Writer.TryComplete();
        }
        if(app!=null){
            using var grace=new CancellationTokenSource(4000);
            try{await app.StopAsync(grace.Token);}
            finally{try{await app.DisposeAsync();}finally{app=null;certificates?.Dispose();}}
        }
        else certificates?.Dispose();
        }finally{
            history.Dispose();admin.Invalidate();
            if(ownsAdmin)admin.Dispose();
        }
    }
}


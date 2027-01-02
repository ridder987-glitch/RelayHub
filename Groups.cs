using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

internal sealed partial class RoomServer {
    const int MemberLeaseMs=60000, ReconnectingMs=10000;
    static readonly JsonSerializerOptions GroupJson=new(JsonSerializerDefaults.Web){
        NumberHandling=JsonNumberHandling.Strict,AllowDuplicateProperties=false
    };
    sealed record GroupInput(string Game,int Version,string Name="",int Capacity=4,bool Private=false,string Code="",RoomFields? Fields=null);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record FieldUpdate(RoomFields Fields);
    sealed class Member(string ip,int slot){
        internal readonly string Token=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        internal readonly PlayerLink Player=new(ip);
        internal readonly int Slot=slot;
        internal string Role=>Slot==0?"Host":"Guest "+Slot;
        internal readonly Queue<(int slot,byte[] data)> Inbox=new();
        internal long Seen=Now,SampleAt,Window=Now;
        internal bool Reconnecting=>Now-Seen>=ReconnectingMs;
        internal int Requests;
    }
    sealed class Party(GroupInput info){
        internal readonly string Id=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        internal readonly string Code=info.Private?Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4)):"";
        internal readonly GroupInput Info=info with {Fields=null};
        // Snapshots are replaced, never modified while the directory is being serialized.
        internal RoomFields Fields=info.Fields??new();
        internal string Status=>Members.Count>1?"Relaying":"Waiting";
        internal readonly Dictionary<int,Member> Members=[];
        internal readonly long Born=Now;
        internal long Bytes;
        internal bool Counted;
    }
    readonly Dictionary<string,Party> groups=[];
    IEnumerable<RoomView> GroupRows()=>groups.Values.Select(p=>new RoomView(p.Id,p.Info.Game,p.Info.Name,
        (p.Info.Private?"Private":"Public")+" / v2",p.Members.Values.Any(m=>m.Reconnecting)?"Reconnecting":p.Status,
        p.Members.Count,(int)((Now-p.Born)/1000),p.Bytes){Capacity=p.Info.Capacity,Version=p.Info.Version,
            Fields=p.Fields.Count>0?p.Fields:null});
    void GroupPlayers(List<PlayerView> players){
        foreach(var p in groups.Values)foreach(var m in p.Members.Values)
            players.Add(m.Player.View(p.Info.Name,m.Role,m.Reconnecting?"Reconnecting":p.Status));
    }
    void DropGroup(Party p,string why){
        if(!groups.Remove(p.Id))return;
        foreach(var m in p.Members.Values)Health.Connection(m.Player,p.Info.Name,m.Role,why,true);
        online-=p.Members.Count;history.Online(online);PublishWatch("left",p.Members.Count);
        Log(p.Info.Name+" / "+why);
    }
    void Drop(Party p,Member m,string why){
        if(m.Slot==0){DropGroup(p,why);return;}
        if(!p.Members.Remove(m.Slot))return;
        foreach(var peer in p.Members.Values){
            int n=peer.Inbox.Count;
            while(n-->0){var frame=peer.Inbox.Dequeue();if(frame.slot!=m.Slot)peer.Inbox.Enqueue(frame);}
        }
        Health.Connection(m.Player,p.Info.Name,m.Role,why,true);
        history.Online(--online);PublishWatch("left",1);Log(p.Info.Name+" / "+m.Role+" / "+why);
    }
    bool DropMember(string id){
        foreach(var p in groups.Values)foreach(var m in p.Members.Values)
            if(m.Player.Id==id){Drop(p,m,"Kicked");return true;}
        return false;
    }
    void RemoveGroups(string? ip){
        foreach(var p in groups.Values.ToArray()){
            if(ip==null||p.Members[0].Player.Ip==ip)DropGroup(p,ip==null?"Hosting stopped":"IP banned");
            else foreach(var m in p.Members.Values.Where(m=>m.Player.Ip==ip).ToArray())Drop(p,m,"IP banned");
        }
    }
    void ExpireGroups(){
        long cutoff=Now-MemberLeaseMs;
        foreach(var p in groups.Values.ToArray()){
            if(p.Members[0].Seen<=cutoff)DropGroup(p,"Host expired");
            else foreach(var m in p.Members.Values.Where(m=>m.Seen<=cutoff).ToArray())Drop(p,m,"Idle");
        }
    }
    async Task GroupRequest(HttpContext c,string ip,string path){
        var r=c.Request;
        if(path=="/v2/rooms"&&r.Method=="GET"){
            string game=r.Query["game"].ToString();
            if(!Tag(game)||!int.TryParse(r.Query["version"],out int ver)||ver<1){await Error(c,400,"game");return;}
            object page;
            lock(gate){
                Sweep();
                bool details=r.Query["details"].ToString()=="1";
                var rule=admin.Games.Get(game,ver);
                int limit=rule?.Capacity??8;
                bool admission=Admit(game,ver,false);
                var rows=groups.Values.Where(p=>!p.Info.Private&&p.Info.Game==game&&p.Info.Version==ver)
                    .Select(p=>new{p,players=p.Members.Count,cap=Math.Min(limit,p.Info.Capacity)});
                if(details){
                    // Keep public full rooms visible but don't present unavailable seats as joinable.
                    page=new{rooms=rows.Where(x=>rule?.AllowJoins!=false&&(admission||x.players>=x.cap))
                        .OrderBy(x=>x.players>=x.cap).Take(30)
                        .Select(x=>new{id=x.p.Id,name=x.p.Info.Name,x.players,
                            capacity=Math.Max(x.players,x.cap),fields=x.p.Fields}).ToArray()};
                }else{
                    page=new{rooms=rows.Where(x=>admission&&x.players<x.cap).Take(30)
                        .Select(x=>new{id=x.p.Id,name=x.p.Info.Name,x.players,capacity=x.cap}).ToArray()};
                }
            }
            await Reply(c,200,page);return;
        }
        string[] parts=path.Split('/');
        if(r.Method!="POST"||!(path=="/v2/rooms"||parts.Length==5&&parts[2]=="rooms"&&parts[4] is "join" or "sync" or "leave" or "resume" or "fields")){
            await Error(c,404,"route");return;
        }
        string op=parts.Length==3?"create":parts[4],id=parts.Length==3?"":parts[3];
        if(r.ContentLength is >1024){await Error(c,413,"length");return;}
        byte[] raw=new byte[1025];
        int used=0;
        while(used<raw.Length){
            int read=await r.Body.ReadAsync(raw.AsMemory(used),c.RequestAborted);
            if(read==0)break;
            used+=read;
        }
        if(used>1024){await Error(c,413,"length");return;}
        Array.Resize(ref raw,used);
        GroupInput? input=null;
        RoomFields? fields=null;
        if(op is "create" or "join"){
            try{input=JsonSerializer.Deserialize<GroupInput>(raw,GroupJson);}catch(JsonException){}
            if(input==null||!Tag(input.Game)||input.Version<1||input.Capacity is <2 or >8||
                input.Fields!=null&&(op!="create"||input.Private||!input.Fields.Valid)||
                op=="create"&&(string.IsNullOrWhiteSpace(input.Name)||input.Name.Length>32||input.Name.Any(ch=>ch<' '||ch>'~'||ch=='"'||ch==92))){
                await Error(c,400,"invalid_room");return;
            }
        }else if(op=="fields"){
            try{fields=JsonSerializer.Deserialize<FieldUpdate>(raw,GroupJson)?.Fields;}catch(JsonException){}
            if(fields==null||!fields.Valid){await Error(c,400,"invalid_fields");return;}
        }else if(op=="resume"&&used!=0){
            await Error(c,400,"empty_body_required");return;
        }
        (int status,object result) reply;
        lock(gate)reply=HandleGroup(c,ip,op,id,input,raw,fields);
        if(reply.status>=400){
            if(reply.status is 403 or 429)ReportAttackSignal(ip);
            Health.Failure(reply.status switch{403=>"Invalid session or blocked address",404=>"Room unavailable",409=>"Room full",429=>"Rate or room limit",_=>"Relay request failed"});
        }
        if(reply.result is byte[] bytesOut){
            c.Response.ContentType="application/octet-stream";c.Response.ContentLength=bytesOut.Length;
            await c.Response.Body.WriteAsync(bytesOut,c.RequestAborted);
        }else await Reply(c,reply.status,reply.result);
    }
    (int,object) HandleGroup(HttpContext c,string ip,string op,string id,GroupInput? data,byte[] body,RoomFields? fields){
        if(stopping||Policy.IsBanned(ip))return (403,new{error="blocked"});
        Party? p;
        if(data!=null){
            Sweep();
            if(op=="create"){
                if(!Admit(data.Game,data.Version,true,data.Private,data.Capacity))return (409,new{error="game_policy"});
                if(groups.Count>=256||groups.Values.Count(g=>g.Members[0].Player.Ip==ip)>=4)return (429,new{error="quota"});
                p=new Party(data);groups.Add(p.Id,p);history.RoomCreated();
            }else{
                if(!groups.TryGetValue(id,out p)||p.Info.Game!=data.Game||p.Info.Version!=data.Version||
                   p.Info.Private&&p.Code!=data.Code)return (404,new{error="unavailable"});
                if(p.Members.Count>=p.Info.Capacity)return (409,new{error="full"});
                if(!Admit(data.Game,data.Version,false,occupants:p.Members.Count))return (409,new{error="game_policy"});
                joins++;history.Joined();if(!p.Counted){history.Relay();p.Counted=true;}
            }
            int slot=Enumerable.Range(0,p.Info.Capacity).First(s=>!p.Members.ContainsKey(s));
            var m=new Member(ip,slot);p.Members.Add(slot,m);
            Health.Connection(m.Player,p.Info.Name,m.Role,"Relay connected");
            history.Online(++online);PublishWatch("joined",1);Log(p.Info.Name+" / "+(slot==0?"Room opened":m.Role+" joined"));
            return (200,new{id=p.Id,token=m.Token,slot,capacity=p.Info.Capacity,code=p.Code});
        }
        if(op=="resume")ExpireGroups();
        string auth=c.Request.Headers.Authorization.ToString();
        if(!groups.TryGetValue(id,out p)||!auth.StartsWith("Bearer ",StringComparison.Ordinal))return (403,new{error="session"});
        var me=p.Members.Values.FirstOrDefault(m=>m.Token==auth[7..]&&m.Player.Ip==ip);
        long now=Now;
        if(me==null||now-me.Seen>=MemberLeaseMs||now-p.Members[0].Seen>=MemberLeaseMs)return (403,new{error="session"});
        if(op=="leave"){Drop(p,me,"Disconnected");return (200,new{ok=true});}
        if(op=="fields"&&(me.Slot!=0||p.Info.Private))return (403,new{error="fields_denied"});
        if(now-me.Window>=1000){me.Window=now;me.Requests=0;}
        if(++me.Requests>30)return (429,new{error="sync_rate"});
        me.Seen=now;
        if(op=="resume"){
            // A polling client already owns its slot for the duration of the lease.
            // Recovery requests fresh state without another join or another history entry.
            me.Inbox.Clear();
            return (200,new{ok=true,slot=me.Slot,capacity=p.Info.Capacity,players=p.Members.Count});
        }
        if(fields!=null){
            p.Fields=fields;
            return (200,new{ok=true});
        }
        if(now>=me.SampleAt){
            me.SampleAt=now+5000;me.Player.Attach(c);var ms=me.Player.Ping(true);
            Health.Ping(me.Player,me.Role,ms);if(ms.HasValue)history.Ping(ms.Value);
        }
        int mask=0;
        foreach(var peer in p.Members.Values){
            mask|=1<<peer.Slot;
            if(peer==me||body.Length==0)continue;
            if(peer.Inbox.Count>=32)peer.Inbox.Dequeue();
            peer.Inbox.Enqueue((me.Slot,body));
        }
        if(body.Length>0){Health.Received(body.Length);Interlocked.Increment(ref packets);}
        using var output=new MemoryStream();output.WriteByte((byte)mask);
        while(me.Inbox.TryDequeue(out var f)){
            output.WriteByte((byte)f.slot);output.WriteByte((byte)f.data.Length);output.WriteByte((byte)(f.data.Length>>8));
            output.Write(f.data);
        }
        int sent=(int)output.Length-1;
        if(sent>0){Health.Sent(sent);history.Relayed(sent);Interlocked.Add(ref bytes,sent);p.Bytes+=sent;}
        me.Player.Bytes+=body.Length+sent;
        return (200,output.ToArray());
    }
}


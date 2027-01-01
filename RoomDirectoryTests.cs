#if DEBUG
using System.Text.Json;
using Microsoft.AspNetCore.Http;

// Exercise size and quota boundaries without hundreds of loopback IP aliases.
internal sealed partial class RoomServer
{
    internal static async Task CheckDirectory(){
        static void Check(bool ok,string check){
            if(!ok)throw new InvalidDataException("Directory: "+check);
        }
        await using var server=new RoomServer(41739);
        server.SetHosting(true);
        const string tag="example-v1",ip="192.0.2.10";
        Creation Info(int port)=>new(tag,new string('z',24),port,"udp");
        Room Listed(string address,int port){
            var room=new Room(Info(port),address,null);
            server.rooms.Add(room.Id,room);
            return room;
        }
        string List(bool enabled=true)=>JsonSerializer.Serialize(server.DirectoryResponse(tag,enabled));
        JsonElement[] Rows(bool enabled=true){
            var json=List(enabled);
            Check(System.Text.Encoding.UTF8.GetByteCount(json)<=8192,"wire size");
            using var doc=JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("rooms").EnumerateArray().Select(e=>e.Clone()).ToArray();
        }
        var request=new DefaultHttpContext().Request;
        request.Headers.Append("X-3DS-Occupancy","1");
        Check(WantsOccupancy(request),"single opt-in");
        request.Headers.Append("X-3DS-Occupancy","1");
        Check(!WantsOccupancy(request),"ambiguous opt-in");
        for(int i=0;i<4;i++){
            var room=Listed(ip,34000+i);
            room.Guest=Secret();room.Reserved=Now+20000;
            Check(server.Remove(room,"Host closed",true,keepPresence:true),"handoff");
            Check(!server.Remove(room,"Late socket close"),"old socket ownership");
            if(i==0)Check(!server.CanHost(ip,room.Info),"duplicate endpoint");
        }
        var snapshot=server.Inspect();
        Check(snapshot.Rooms.Length==4&&snapshot.Rooms.All(r=>r.Status=="Direct"&&r.Players==2)&&snapshot.Admin!.Players.Length==0&&
            snapshot.Admin.History.Daily[0] is {Direct:4,Relays:0,Unconfirmed:0},"direct counts and dashboard isolation");
        Check(!server.CanHost(ip,Info(34100))&&Rows(false).Length==0,"host quota");
        var id=server.presences.Keys.First();
        server.Kick(id);
        Check(server.CanHost(ip,Info(34100))&&Rows().Length==3,"kick frees a slot");
        var available=Listed(ip,34100);
        Check(!server.CanHost(ip,Info(34101)),"shared presence and room quota");
        var mixed=Rows();
        Check(mixed[0].GetProperty("id").GetString()==available.Id&&mixed[0].GetProperty("players").GetInt32()==1&&
            mixed.Skip(1).All(r=>r.GetProperty("players").GetInt32()==2),"available before full");
        server.Disconnect(ip);
        Check(Rows().Length==0,"host ban cleanup");
        var relay=Listed(ip,34101);
        relay.Expires=Now-1;relay.Hosting=relay.Visiting=true;relay.Relay.Paired=true;
        relay.Visitor=new PlayerLink("192.0.2.11");
        server.online=2;
        Check(Rows().Single().GetProperty("players").GetInt32()==2&&Rows(false).Length==0,"paired beyond original host lease");
        relay.Visitor.LastData=Now-90001;
        Check(Rows().Length==0,"inactive relay cleanup");
        var direct=Listed(ip,34200);
        direct.Guest=Secret();direct.Reserved=Now+20000;
        server.Remove(direct,"Host closed",true,keepPresence:true);
        for(int i=0;i<255;i++)Listed("198.51.100."+(1+i/4),35000+i);
        Check(!server.CanHost("203.0.113.1",Info(36000)),"combined global limit");
        var first=List();
        foreach(var r in server.rooms.Values)r.Expires+=Random.Shared.Next(10000);
        Check(first==List(),"heartbeat-stable order");
        foreach(bool enabled in new[]{true,false}){
            var rows=Rows(enabled);
            Check(rows.Length==30&&rows.Select(r=>r.GetProperty("id").GetString()).Distinct().Count()==30,"30 unique IDs");
            foreach(var row in rows){
                Check(row.EnumerateObject().Count()==(enabled?4:3)&&row.GetProperty("name").GetString()!.Length==24&&
                    row.GetProperty("protocol").GetString()=="udp"&&
                    (!enabled||row.GetProperty("players").GetInt32()==1),"projection and open-first truncation");
            }
        }
        foreach(var room in server.rooms.Values)room.Fields=new RoomFields {
            ["abcdefghijkl"]=int.MinValue,["bcdefghijklm"]=int.MinValue,
            ["cdefghijklmn"]=int.MinValue,["defghijklmno"]=int.MinValue};
        Check(Rows().All(r=>r.GetProperty("fields").EnumerateObject().Count()==4),"maximum fields and wire size");
        server.presences[direct.Id].Expires=Now;
        server.Sweep();
        Check(server.CanHost("203.0.113.1",Info(36000)),"expired presence frees capacity");
        var match=server.rooms.Values.First();
        match.Guest=Secret();match.Reserved=Now+20000;
        server.Remove(match,"Host closed",true,keepPresence:true);
        server.SetHosting(false);
        Check(server.presences.Count==0&&server.rooms.Count==0,"pause cleanup");
        Console.WriteLine("PASS 30 rows / 8192 bytes, stable order, 4/256 quotas, one direct count, idle cleanup, kick, ban and pause");
    }
}
#endif


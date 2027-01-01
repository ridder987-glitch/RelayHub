using Microsoft.AspNetCore.Http;

internal sealed partial class RoomServer
{
    private const int LeaseMs=120000;
    private sealed record DirectoryRow(string Id,string Game,string Name,string Protocol,long Born,int Players,RoomFields? Fields);
    // Detached from Room: no guest, socket, join credential or cancellation state.
    // Host address and peer port are used only for existing quotas and bans.
    private sealed class Presence(DirectoryRow row,string token,string ip,int port,long expires){
        internal DirectoryRow Row=row;
        internal readonly string HostToken=token,HostIp=ip;
        internal readonly int HostPort=port;
        internal long Expires=expires;
    }
    private readonly Dictionary<string,Presence> presences=new();
    private static bool WantsOccupancy(HttpRequest req)=>
        req.Headers["X-3DS-Occupancy"].ToString()=="1";
    private static DirectoryRow Row(Room r,int count)=>
        new(r.Id,r.Info.Game,r.Info.Name,r.Info.Protocol,r.Born,count,r.Fields);

    // Called after Sweep under gate. A handoff transfers its hosting slot.
    private bool CanHost(string ip,Creation info){
        if(rooms.Count+presences.Count>=256)return false;
        int count=0;
        foreach(var r in rooms.Values)
            if(r.Ip==ip&&(++count>=4||
                (r.Info.Game==info.Game&&r.Info.Protocol==info.Protocol&&r.Info.Port==info.Port)))return false;
        foreach(var p in presences.Values)
            if(p.HostIp==ip&&(++count>=4||
                (p.Row.Game==info.Game&&p.Row.Protocol==info.Protocol&&p.HostPort==info.Port)))return false;
        return true;
    }

    private object DirectoryResponse(string game,bool occupancy){
        var rows=new List<DirectoryRow>();
        lock(gate){
            Sweep();
            long now=Now;
            bool allowJoin=Admit(game,1,false);
            foreach(var r in rooms.Values){
                if(r.Code!=null||r.Info.Game!=game)continue;
                if(r.Paired){
                    if(occupancy)rows.Add(Row(r,2));
                }else if(allowJoin&&r.Expires>now&&r.Guest==null&&!r.Visiting)rows.Add(Row(r,1));
            }
            if(occupancy)foreach(var p in presences.Values)
                if(p.Expires>now&&p.Row.Game==game)rows.Add(p.Row);
        }
        // Explicit projection keeps private fields out of JSON. Even 30 maximum
        // ASCII names and 32-character IDs fit well below the 8192-byte cap.
        var sorted=rows.OrderBy(r=>r.Players).ThenByDescending(r=>r.Born)
            .ThenBy(r=>r.Id,StringComparer.Ordinal).Take(30);
        if(occupancy)return new {rooms=sorted.Select(r=>r.Fields is {Count:>0}
            ? (object)new{id=r.Id,name=r.Name,protocol=r.Protocol,players=r.Players,fields=r.Fields}
            : new{id=r.Id,name=r.Name,protocol=r.Protocol,players=r.Players}).ToArray()};
        return new {rooms=sorted.Select(r=>new{id=r.Id,name=r.Name,protocol=r.Protocol}).ToArray()};
    }
}


using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed record GamePolicy(string Game,int Version,int Capacity=8,int MaxRooms=0,int MaxPlayers=0,
                                  bool Hosting=true,bool AllowPrivate=true,bool AllowJoins=true)
{
    internal void Validate(){
        if(Game==null||!Regex.IsMatch(Game,@"\A[a-z0-9_-]{1,32}\z")||Version is <1 or >65535||
           Capacity is <2 or >8||MaxRooms is <0 or >65535||MaxPlayers is <0 or >65535)
            throw new ArgumentException("Invalid game ID, version or limits.");
    }
    public string Command(){
        Validate();
        return FormattableString.Invariant($"game set {Game} {Version} {Capacity} {MaxRooms} {MaxPlayers} {(Hosting?1:0)} {(AllowPrivate?1:0)} {(AllowJoins?1:0)}");
    }
    public static string Delete(string game,int version){
        new GamePolicy(game,version).Validate();
        return FormattableString.Invariant($"game delete {game} {version}");
    }
}

internal sealed class GamePolicyStore
{
    readonly string path;
    static string LegacyPath=>Path.Combine(Hub.Home,"games.json");
    readonly object edits=new();
    volatile Dictionary<(string,int),GamePolicy> rules=[];
    sealed record Profile(string Game,int Version);
    internal GamePolicyStore(string? directory){
        path=Path.Combine(directory??Hub.Home,"game-policies.json");
        try{
            foreach(var rule in JsonSerializer.Deserialize<GamePolicy[]>(File.ReadAllBytes(path))??throw new InvalidDataException()){
                if(rule==null)throw new InvalidDataException("Invalid game rule.");
                rule.Validate();
                rules.Add((rule.Game,rule.Version),rule);
            }
        }catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException){
            string legacy=directory!=null?Path.Combine(directory,"games.json"):LegacyPath;
            if(!File.Exists(legacy))return;
            foreach(var profile in JsonSerializer.Deserialize<Profile[]>(File.ReadAllBytes(legacy))??throw new InvalidDataException()){
                var rule=new GamePolicy(profile.Game,profile.Version);
                rule.Validate();
                rules[(rule.Game,rule.Version)]=rule;
            }
            Save(rules);
        }
    }
    internal GamePolicy[] List()=>rules.Values.ToArray();
    internal GamePolicy? Get(string game,int version)=>rules.GetValueOrDefault((game,version));
    internal void Execute(string[] f){
        static int Number(string s)=>int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out int n)?n:
            throw new ArgumentException("Expected a number.");
        static bool Flag(string s)=>s switch{"0"=>false,"1"=>true,_=>throw new ArgumentException("Expected 0 or 1.")};
        bool delete=f.Length==4&&f[1]=="delete";
        if(!delete&&(f.Length!=10||f[1]!="set"))throw new ArgumentException("Invalid game command.");
        var rule=delete?new GamePolicy(f[2],Number(f[3])):new GamePolicy(f[2],Number(f[3]),Number(f[4]),
            Number(f[5]),Number(f[6]),Flag(f[7]),Flag(f[8]),Flag(f[9]));
        rule.Validate();
        lock(edits){
            var next=new Dictionary<(string,int),GamePolicy>(rules);
            var key=(rule.Game,rule.Version);
            if(delete)next.Remove(key);
            else next[key]=rule;
            if(next.Count>1024)throw new InvalidOperationException("Maximum of 1024 game rules reached.");
            Save(next);
            rules=next;
        }
    }
    void Save(Dictionary<(string,int),GamePolicy> next){
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(next.Values));
                File.Move(temp,path,true);
            }finally{File.Delete(temp);}
    }
}

internal sealed partial class RoomServer
{
    // Called after Sweep, under gate. Both protocol generations share version 1.
    // Admission never revokes an issued reservation or kicks an existing member.
    bool Admit(string game,int version,bool create,bool isPrivate=false,int capacity=2,int occupants=1){
        var rule=admin.Games.Get(game,version);
        if(rule==null)return true;
        if(create?(!rule.Hosting||capacity>rule.Capacity||isPrivate&&!rule.AllowPrivate):
                  (!rule.AllowJoins||occupants>=rule.Capacity))return false;
        if(rule.MaxPlayers==0&&(!create||rule.MaxRooms==0))return true;
        int count=0,players=0;
        if(version==1){
            foreach(var room in rooms.Values)if(room.Info.Game==game){
                count++;players+=room.Guest==null?1:2;
            }
            foreach(var p in presences.Values)if(p.Row.Game==game){
                count++;players+=p.Row.Players;
            }
        }
        foreach(var group in groups.Values)if(group.Info.Game==game&&group.Info.Version==version){
            count++;players+=group.Members.Count;
        }
        return (!create||rule.MaxRooms==0||count<rule.MaxRooms)&&(rule.MaxPlayers==0||players<rule.MaxPlayers);
    }
}

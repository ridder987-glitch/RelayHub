#if DEBUG
using System.Net.Http.Json;
using System.Text.Json;

internal static class GamePolicyCheck
{
    internal static async Task Run(){
        using var admin=new Administration(false);
        string dir=admin.DirectoryName!;
        File.WriteAllText(Path.Combine(dir,"games.json"),"""[{"Game":"legacy","Version":7}]""");
        var imported=new GamePolicyStore(dir);
        if(imported.Get("legacy",7)!=new GamePolicy("legacy",7))throw new Exception("Profile migration failed.");
        imported.Execute(GamePolicy.Delete("legacy",7).Split(' '));
        if(new GamePolicyStore(dir).List().Length!=0)throw new Exception("Deleted profile reimported.");
        foreach(string invalid in new[]{"game set abc 0 8 0 0 1 1 1","game set abc 1 9 0 0 1 1 1",
            "game delete bad! 1","game set abc 1 2 0 -1 1 0 0","game set abc 1 2 0 0 1 2 1"}){
            try{admin.Execute(invalid,null);throw new Exception("Invalid game command accepted.");}
            catch(ArgumentException){}
        }
        await using var server=new RoomServer(41728,controls:admin);
        await server.StartAsync();
        using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){
            BaseAddress=new Uri("http://127.0.0.1:41728/"),Timeout=TimeSpan.FromSeconds(5)};
        const string game="policy";
        object Party(int version=1,int capacity=4,bool hidden=false)=>new{game,version,capacity,name="Room",@private=hidden};
        object Legacy(bool hidden=false)=>new{game,port=28500,protocol="tcp",name="Room",@private=hidden};
        async Task<JsonElement> Post(string path,object data,int expected=200){
            using var body=new StringContent(JsonSerializer.Serialize(data),System.Text.Encoding.UTF8,"application/json");
            using var r=await http.PostAsync(path,body);
            if((int)r.StatusCode!=expected)throw new Exception($"{path} expected {expected}, got {r.StatusCode}");
            return await r.Content.ReadFromJsonAsync<JsonElement>();
        }
        var policy=new GamePolicy(game,1,4,2,3,true,false,true);
        void Set(GamePolicy p)=>admin.Execute(p.Command(),server);
        Set(policy);
        await Post("v1/rooms",Legacy(true),409);
        await Post("v2/rooms",Party(hidden:true),409);
        await Post("v2/rooms",Party(capacity:5),409);
        var old=await Post("v1/rooms",Legacy(),201);
        string legacy="v1/rooms/"+old.GetProperty("id").GetString();
        var group=await Post("v2/rooms",Party());
        string path="v2/rooms/"+group.GetProperty("id").GetString();
        await Post("v2/rooms",Party(2,8,true));
        await Post("v2/rooms",Party(),409);
        Set(policy with{AllowJoins=false});
        await Post(legacy+"/join",new{},409);
        await Post(path+"/join",Party(),409);
        Set(policy with{Hosting=false});
        await Post("v1/rooms",Legacy(),409);
        await Post("v2/rooms",Party(),409);
        await Post(legacy+"/join",new{});
        Set(policy);
        await Post(path+"/join",Party(),409);
        using(var close=new HttpRequestMessage(HttpMethod.Post,legacy+"/close")){
            close.Headers.Authorization=new("Bearer",old.GetProperty("token").GetString());
            close.Headers.Add("X-3DS-Occupancy","1");
            close.Headers.Add("X-3DS-Connection","direct");
            using var closed=await http.SendAsync(close);
            if(!(await closed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("presence").GetBoolean())
                throw new Exception("No retained presence.");
        }
        await Post(path+"/join",Party(),409);
        Set(policy with{MaxPlayers=4});
        var races=await Task.WhenAll(Enumerable.Range(0,4).Select(async _=>{
            using var r=await http.PostAsJsonAsync(path+"/join",Party());
            return (int)r.StatusCode;
        }));
        if(races.Count(n=>n==200)!=1||races.Count(n=>n==409)!=3)throw new Exception("Concurrent player limit failed.");
        Set(policy with{MaxPlayers=0,Capacity=2});
        await Post(path+"/join",Party(),409);
        Set(policy with{MaxPlayers=1,Hosting=false,AllowJoins=false});
        using var sync=new HttpRequestMessage(HttpMethod.Post,path+"/sync");
        sync.Headers.Authorization=new("Bearer",group.GetProperty("token").GetString());
        using var reply=await http.SendAsync(sync);
        if((await reply.Content.ReadAsByteArrayAsync())[0]!=3)throw new Exception("Existing members lost.");
        admin.Execute(GamePolicy.Delete(game,1),server);
        await Post(path+"/join",Party());
        Console.WriteLine("PASS game migration, validation, version isolation, mixed room quotas, reservation, presence, racing joins, cap reduction and session continuity");
    }
}
#endif

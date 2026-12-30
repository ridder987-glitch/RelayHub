using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

internal sealed record PairedPhone(string Id,string Name,string Key,DateTimeOffset Added,bool Monitoring=false);
internal sealed record PhonePanel(bool Enabled,bool AllowNew,PairedPhone[] Devices,string? Problem,string? Username=null);
internal sealed class PhoneAccess
{
    private sealed record Config(string? Hash, bool AllowNew, PairedPhone[] Devices,string? Username=null);
    private sealed record Session(string Token,DateTimeOffset Expires);
    static readonly PasswordHasher<string> hasher=new(Options.Create(new PasswordHasherOptions{IterationCount=220000}));
    static readonly string account="Relay Admin";
    readonly string file;
    readonly object gate=new();
    readonly Dictionary<string,Session> sessions=new();
    readonly Dictionary<string,Queue<long>> failures=new();
    readonly SemaphoreSlim verifiers=new(2,2);
    volatile Config config=new(null,false,[]);
    long window;
    int attempts;
    internal string? Problem {get;}
    // A packaged launcher can redirect LocalAppData into its private cache.
    // Use the same per-user location for the shortcut and the boot task.
    // A test or local sandbox must continue to use its own isolated store.
    internal static string AccountFile(string? directory){
        if(directory==null){
            string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if(!Path.IsPathFullyQualified(home))throw new IOException("Windows profile unavailable.");
            directory=Path.Combine(home,".relayhub");
        }
        return Path.Combine(directory,"phones.json");
    }
    internal PhoneAccess(string? directory){
        file=AccountFile(directory);
        try{
            using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if(input.Length>65536)throw new InvalidDataException();
            var data=JsonSerializer.Deserialize<Config>(input);
            if(data?.Devices==null||data.Devices.Length>16||data.Devices.Any(d=>d==null||!Guid.TryParseExact(d.Id,"N",out _)||
                d.Key==null||d.Key.Length!=44||string.IsNullOrWhiteSpace(d.Name)))throw new InvalidDataException();
            if(data.Username!=null&&!ValidUsername(data.Username))throw new InvalidDataException();
            config=data;
        }catch(Exception ex)when(ex is FileNotFoundException or DirectoryNotFoundException){}
        catch(Exception){Problem="Unable to load phones.json. Phone access is disabled.";}
    }
    internal static bool ValidUsername(string username)=>username.Length is >=1 and <=32 &&
        username.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-' or '_');
    internal static string MakeHash(string password){
        if(password.Length is <15 or >128||string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("Use a password of 15 to 128 characters.");
        return hasher.HashPassword(account,password);
    }
    internal bool Enabled=>config.Hash!=null;
    internal int Count=>config.Devices.Length;
    internal static string Key(X509Certificate2 cert)=>Convert.ToBase64String(
        SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));
    internal bool Accept(X509Certificate2 cert){
        var now=DateTime.UtcNow;
        return Enabled&&now>=cert.NotBefore.ToUniversalTime()&&now<=cert.NotAfter.ToUniversalTime();
    }
    void Save(Config value){
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(value));
            File.Move(temp,file,true);
            config=value;
        }finally{try{File.Delete(temp);}catch(IOException){}}
    }
    internal PhonePanel Local(string action){
        lock(gate){
            if(Problem!=null||action=="list")return new(Enabled,config.AllowNew,config.Devices,Problem,config.Username);
            if(action.StartsWith("password ",StringComparison.Ordinal)||action.StartsWith("credentials ",StringComparison.Ordinal)){
                var hash=action[9..];
                string? user=config.Username;
                if(action.StartsWith("credentials ",StringComparison.Ordinal)){
                    var parts=action[12..].Split(' ',2);
                    user=parts[0];
                    if(!ValidUsername(user))throw new ArgumentException("Use 1–32 letters, numbers, dots, dashes or underscores.");
                    hash=parts.Length==2?parts[1]:config.Hash??throw new ArgumentException("Enter a password.");
                }
                if(hash.Length>256 || Convert.FromBase64String(hash).Length!=61)
                    throw new ArgumentException("Invalid password settings.");
                Save(config with {Hash=hash,Username=user,AllowNew=!Enabled||config.AllowNew,
                    Devices=config.Devices.Select(d=>d with {Monitoring=false}).ToArray()});
                sessions.Clear();failures.Clear();
            }else if(action=="disable"){
                Save(new(null,false,[]));sessions.Clear();
            }else if(action=="allow"||action=="lock"){
                if(!Enabled)throw new InvalidOperationException("Set your password first.");
                Save(config with {AllowNew=action=="allow"});
            }else if(action.StartsWith("revoke ",StringComparison.Ordinal)){
                string id=action[7..];
                var match=config.Devices.SingleOrDefault(d=>d.Id==id)??throw new InvalidOperationException("Device already removed.");
                Save(config with {Devices=config.Devices.Where(d=>d.Id!=id).ToArray(),AllowNew=false});
                sessions.Remove(match.Key);
            }else throw new ArgumentException("Unknown local action.");
            return new(Enabled,config.AllowNew,config.Devices,null,config.Username);
        }
    }
    internal (int Status,string? Token) Login(string ip,string key,string? password,string? name,string? authorization=null,string? username=null){
        var initial=config;
        if(initial.Hash==null||password==null||password.Length is <15 or >128)return (403,null);
        lock(gate){
            if(!initial.AllowNew&&!initial.Devices.Any(d=>d.Key==key))return (403,null);
            long now=Environment.TickCount64;
            if(failures.Count>=512){
                foreach(var k in failures.Where(e=>e.Value.Count==0||now-e.Value.Last()>60000).Select(e=>e.Key).ToArray())failures.Remove(k);
            }
            if(!failures.TryGetValue(ip,out var q)){
                if(failures.Count>=512)return (429,null);
                failures[ip]=q=new();
            }
            while(q.Count>0&&now-q.Peek()>60000)q.Dequeue();
            if(q.Count>=5)return (429,null);
            q.Enqueue(now);
        }
        if(!verifiers.Wait(0))return (429,null);
        try{
            var verified=hasher.VerifyHashedPassword(account,initial.Hash,password);
            if(verified==PasswordVerificationResult.Failed||
                (authorization==null&&initial.Username!=null&&!string.Equals(initial.Username,username?.Trim(),StringComparison.OrdinalIgnoreCase)))
                return (403,null);
            lock(gate){
                if(initial!=config)return (403,null);
                if(authorization!=null){
                    if(!Authorized(key,authorization))return (401,null);
                    failures.Remove(ip);return (200,null);
                }
                if(!config.Devices.Any(d=>d.Key==key)){
                    if(!config.AllowNew||config.Devices.Length>=16)return (403,null);
                    string safe=new((name??"").Where(c=>char.IsLetterOrDigit(c)||" _.-".Contains(c)).Take(36).ToArray());
                    if(string.IsNullOrWhiteSpace(safe))safe="Android phone";
                    var phone=new PairedPhone(Guid.NewGuid().ToString("N"),safe,key,DateTimeOffset.UtcNow);
                    Save(config with {AllowNew=false,Devices=[..config.Devices,phone]});
                }
                failures.Remove(ip);
                string token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                sessions[key]=new(token,DateTimeOffset.UtcNow.AddHours(12));
                return (200,token);
            }
        }finally{verifiers.Release();}
    }
    internal bool Authorized(string key,string bearer,bool logout=false){
        lock(gate){
            if(!sessions.TryGetValue(key,out var session)||session.Expires<=DateTimeOffset.UtcNow||
                bearer.Length!=71||!CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes("Bearer "+session.Token),System.Text.Encoding.ASCII.GetBytes(bearer)))return false;
            if(logout)sessions.Remove(key);
            return true;
        }
    }
    internal bool UpdateFromPhone(string key,string auth,string action,string? replacement){
        if(action=="password")action="password "+MakeHash(replacement??"");
        else if(action!="allow"&&action!="lock"&&!action.StartsWith("revoke ",StringComparison.Ordinal))return false;
        lock(gate){
            if(!Authorized(key,auth))return false;
            if(action.StartsWith("revoke ")&&!config.Devices.Any(d=>d.Id==action[7..]&&d.Key!=key))return false;
            Local(action);
            return true;
        }
    }
    internal bool CanMonitor(string key)=>Enabled&&config.Devices.Any(d=>d.Key==key&&d.Monitoring);
    internal bool SetMonitoring(string key,string auth,bool enable){
        lock(gate){
            if(enable&&!Authorized(key,auth))return false;
            if(!config.Devices.Any(d=>d.Key==key))return false;
            if(CanMonitor(key)!=enable)
                Save(config with {Devices=config.Devices.Select(d=>d.Key==key?d with {Monitoring=enable}:d).ToArray()});
            return true;
        }
    }
    internal bool WithinBudget(){
        lock(gate){
            var now=Environment.TickCount64;
            if(now-window>60000){window=now;attempts=0;}
            return ++attempts<=120;
        }
    }
}


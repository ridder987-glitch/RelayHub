using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;

internal sealed record PlayerView(string Id, string Room, string Role, string Ip, string State,
                                  int Seconds, double? Ping, long Bytes);
internal sealed record AdminView(PlayerView[] Players, BanEntry[] Bans, string[] Alerts, HistoryView History){
    internal static readonly ProtectionView Defaults=new(true,"normal",0,false,0,0,0,0,[]);
    public ProtectionView Protection {get;init;}=Defaults;
}

internal sealed class Administration : IDisposable
{
    readonly bool ephemeral;
    internal readonly string? DirectoryName;
    internal readonly GamePolicyStore Games;
    internal readonly Security Policy;
    internal readonly AttackProtection Protection;
    internal readonly PhoneAccess Phones;
    internal readonly RelayHealth Health;
    HistoryView? previous;
    DateOnly observed;
    internal Administration(bool external, string? directory=null)
    {
        ephemeral=!external && directory==null;
        DirectoryName=ephemeral ? Directory.CreateTempSubdirectory("3ds-local-").FullName : directory;
        Games=new GamePolicyStore(DirectoryName);
        Policy=new Security(DirectoryName);
        Protection=new AttackProtection(DirectoryName);
        Phones=new PhoneAccess(DirectoryName);
        Health=new RelayHealth(DirectoryName);
    }
    internal AdminView Read(PlayerView[] players,History? history)
        => new(players,Policy.Bans(),Policy.Events(),history?.Inspect() ?? (previous??=History.Read(DirectoryName))){Protection=Protection.Read()};
    internal void Invalidate()=>previous=null;
    internal Snapshot Stopped(){
        var today=DateOnly.FromDateTime(DateTime.Now);
        if(observed!=today){observed=today;previous=null;}
        return new Snapshot([],0,0,0,[]){GamePolicies=Games.List(),Admin=Read([],null),Health=Health.Read(false)};
    }
    internal void Execute(string command, RoomServer? server)
    {
        string[] fields=command.Split(' ');
        if(fields[0]=="protection"){
            if(server==null)Protection.Configure(fields);else server.ConfigureProtection(fields);
            return;
        }
        if(fields[0]=="game"){Games.Execute(fields);return;}
        if(fields.Length==2 && fields[0]=="player" && Guid.TryParseExact(fields[1],"N",out _)){
            if(server==null || !server.KickPlayer(fields[1]))throw new InvalidOperationException("Player has already left.");
            return;
        }
        if(fields.Length is <2 or >3 || !IPAddress.TryParse(fields[1],out var address)
            || address.AddressFamily!=AddressFamily.InterNetwork || address.ToString()!=fields[1])
            throw new ArgumentException("Enter a valid IPv4 address.");
        string ip=address.ToString();
        if(fields.Length==2 && fields[0]=="unban"){
            if(!Policy.Unban(ip))throw new InvalidOperationException("This address is no longer banned.");
        } else if(fields.Length==3 && fields[0]=="ban" && int.TryParse(fields[2],out int minutes)
                  && minutes is 0 or 15 or 60 or 1440 or 10080){
            Policy.Ban(ip,minutes==0 ? null : TimeSpan.FromMinutes(minutes));
            server?.Disconnect(ip);
        } else throw new ArgumentException("Unknown moderation command.");
    }
    public void Dispose()
    {
        Health.Dispose();
        Policy.Dispose();
        if(ephemeral) {
            try{Directory.Delete(DirectoryName!,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}

// The provider reads smoothed TCP round-trip time from the same socket Kestrel
// is already serving. There is no additional game message or network probe.
internal sealed class PlayerLink(string ip)
{
    internal readonly string Id=Guid.NewGuid().ToString("N");
    internal string Ip=ip;
    internal long Born=Environment.TickCount64,Bytes,LastData=Environment.TickCount64;
    Socket? socket;
    private readonly byte[] tcpInfo=new byte[256];
    private static readonly byte[] version=new byte[4];
    internal double? LastPing=>ping;
    long lastSample;
    double? ping;
    internal void Attach(HttpContext context)
    {
        Ip=context.Connection.RemoteIpAddress!.ToString();
        socket=context.Features.Get<IConnectionSocketFeature>()?.Socket;
        lastSample=0;
    }
    internal double? Ping(bool refresh=false){
        if(socket==null)return null;
        if(!refresh && lastSample!=0 && Environment.TickCount64-lastSample<2000)return ping;
        lastSample=Environment.TickCount64;
        try{
            // Windows SIO_TCP_INFO, TCP_INFO_v0.RttUs (byte offset 20).
            int size=socket.IOControl(unchecked((int)0xD8000027),version,tcpInfo);
            if(size>=24){
                uint micros=BitConverter.ToUInt32(tcpInfo,20);
                if(micros!=uint.MaxValue)return ping=micros/1000.0;
            }
        }catch(Exception e) when(e is SocketException or ObjectDisposedException or InvalidOperationException or NotSupportedException){}
        return ping=null;
    }
    internal PlayerView View(string room,string role,string state)=>
        new(Id,room,role,Ip,state,(int)((Environment.TickCount64-Born)/1000),Ping(),Interlocked.Read(ref Bytes));
}


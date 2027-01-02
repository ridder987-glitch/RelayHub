internal sealed partial class RoomServer
{
    // Only transport peer addresses are used. Keep one bounded table and one small
    // rolling alert queue, irrespective of the volume or length of an incident.
    readonly Dictionary<string,int> rejectedByPeer=new();
    readonly HashSet<string> pendingBans=new();
    readonly Queue<(long At,string Ip)> rejected=new();
    long bucket=-1,lastTick=-1,nextAlert,nextMedium,nextCritical,retryRecovery,quietAfter;
    int incoming,connections,streak,evidence,seriesCount,seriesSources,peers,severePeers,total;
    bool delayed;
    (int alert,int ban,int sources,int accepts) Limits()=>admin.Protection.Read().Sensitivity switch{
        "low"=>(12,36,6,240),
        "high"=>(5,16,3,80),
        _=>(8,24,4,160)
    };
    void ResetDetection(){
        bucket=-1;lastTick=-1;quietAfter=retryRecovery=0;
        streak=evidence=seriesCount=seriesSources=0;
        pendingBans.Clear();rejected.Clear();nextAlert=nextCritical=nextMedium=0;
        Interlocked.Exchange(ref incoming,0);
        ClearBucket();
    }
    void ClearBucket(){
        rejectedByPeer.Clear();peers=severePeers=total=connections=0;delayed=false;
    }
    void CountRejection(string ip,int ban,bool allowBan){
        if(!rejectedByPeer.TryGetValue(ip,out int n)&&rejectedByPeer.Count>=4096)return;
        if(n>=1000000)return;
        rejectedByPeer[ip]=++n;
        if(total<int.MaxValue/4)total++;
        if(n==ban/2)peers++;
        if(n==ban){
            severePeers++;
            if(allowBan&&pendingBans.Count<512&&!Policy.IsBanned(ip))pendingBans.Add(ip);
        }
    }
    internal void ReportAttackSignal(string ip){
        lock(gate){
            if(disposing||!Tls||locked)return;
            long now=admin.Protection.Ticks();
            AdvanceWindow(now);
            if(locked)return;
            var limits=Limits();
            CountRejection(ip,limits.ban,true);
            if(now<nextAlert)return;
            while(rejected.TryPeek(out var old)&&now-old.At>=30000)rejected.Dequeue();
            rejected.Enqueue((now,ip));
            int count=rejected.Count;
            if(count<limits.alert*4){
                if(count<limits.alert)return;
                count=rejected.Count(e=>e.Ip==ip);
                if(count<limits.alert)return;
            }
            nextAlert=now+60000;
            int sources=rejected.Select(x=>x.Ip).Distinct().Count();
            rejected.Clear();
            Policy.Report(ip,"Suspicious request burst detected");
            admin.Protection.Add("Low","Suspicious request burst. Rate limits active.",count,sources);
            PublishWatch("attack",count);
        }
    }
    internal void ObserveConnection()=>Interlocked.Increment(ref incoming);
    internal void ObserveBlocked(string ip){
        lock(gate){
            if(disposing||!locked||!admin.Protection.Read().Automatic)return;
            long now=admin.Protection.Ticks();
            AdvanceWindow(now);
            var limits=Limits();
            CountRejection(ip,limits.ban,false);
            if(peers>=limits.sources)quietAfter=now+30000;
        }
    }
    void AdvanceWindow(long now){
        long current=now/10000;
        if(bucket<0){bucket=current;return;}
        if(current<=bucket)return;
        var limits=Limits();
        if(Hosting&&bucket+1==current&&peers>=limits.sources){
            streak++;
            if(connections>=limits.accepts||delayed||severePeers>=limits.sources)evidence++;
            seriesCount+=total;seriesSources=Math.Max(seriesSources,peers);
        }else streak=evidence=seriesCount=seriesSources=0;
        bucket=current;ClearBucket();
        if(streak<3)return;
        bool critical=evidence>=2&&now>=nextCritical;
        int count=seriesCount,sources=seriesSources;
        streak=evidence=seriesCount=seriesSources=0;
        if(!critical)return;
        bool auto=admin.Protection.Read().Enabled;
        if(auto){
            try{ChangeLockdown(true,true);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
                StorageFailure();
                admin.Protection.Clear();
            }
        }
        nextCritical=now+60000;
        string message=!auto?"Sustained multi-source flood. Automatic lockdown disabled.":
            !admin.Protection.Read().Automatic?"Lockdown active. Check storage before restart.":
            "Sustained multi-source flood. Automatic lockdown activated.";
        admin.Protection.Add("Critical",message,count,sources);
        Policy.Report("127.0.0.1",message);
        PublishWatch("critical",count);
    }
    internal void ProtectionTick(){
        lock(gate){
            if(disposing||!Tls)return;
            var protection=admin.Protection;
            long now=protection.Ticks();
            if(lastTick>=0&&now-lastTick>=1750)delayed=true;
            lastTick=now;
            int opened=Interlocked.Exchange(ref incoming,0);
            connections=(int)Math.Min(int.MaxValue,(long)connections+Math.Max(0,opened));
            if(pendingBans.Count!=0){
                try{
                    var added=Policy.BanTemporary(pendingBans);
                    foreach(string ip in added)Disconnect(ip);
                    if(added.Length>0){
                        protection.Add("Medium","Automatic 10-minute multiplayer ban.",added.Length,added.Length);
                        if(now>=nextMedium){PublishWatch("tempban",added.Length);nextMedium=now+60000;}
                    }
                    if(added.Length<pendingBans.Count&&Policy.Bans().Length>=4096)
                        Policy.Report("127.0.0.1","Ban list full. Review active bans.");
                }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){StorageFailure();}
                finally{pendingBans.Clear();}
            }
            AdvanceWindow(now);
            var state=protection.Read();
            if(locked&&state.Enabled&&state.Automatic&&state.RecoverAt>0&&
                protection.Utc()>=state.RecoverAt&&now>=retryRecovery){
                try{
                    if(now<quietAfter){
                        protection.Defer();
                        protection.Add("Recovery","Recovery delayed one minute due to ongoing traffic.",total,peers);
                    }else ChangeLockdown(false,true);
                }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException){
                    retryRecovery=now+60000;StorageFailure();
                }
            }
            FlushProtection();
        }
    }
}

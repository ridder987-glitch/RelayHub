using System.Diagnostics;
using System.Text.Json;

internal sealed record HealthView(int Score,string Summary,double Cpu,long Memory,long[] Upload,long[] Download,
    string[] Alerts,FailureView[] Failures,ConnectionView[] Connections);
internal sealed record FailureView(string Cause,int Count);
internal sealed record ConnectionView(long At,string Ip,string Room,string Role,string Event,int Seconds,double? Ping);

// Measurements are owned by the serving process, even when the dashboard is
// closed. The desktop and approved phones read the same snapshots.
internal sealed class RelayHealth : IDisposable
{
    private const int Window=900000, Limit=60;
    private const long Retain=7*86400000L;
    private readonly object gate=new(),io=new();
    private readonly Process process=Process.GetCurrentProcess();
    private readonly System.Threading.Timer timer;
    private readonly string path;
    private readonly Queue<ConnectionView> entries=new();
    private readonly Dictionary<string,Queue<long>> drops=new();
    private readonly Dictionary<string,(string label,double average,int samples,string? alert)> latency=new();
    private readonly Queue<long> up=new(),down=new();
    private readonly Dictionary<string,Counter> failures=new();
    private long uploaded,downloaded,previous,previousCpu=-1,memory,lastWrite;
    private double cpu=-1;
    private bool dirty,disposed,storageError;
    private sealed class Counter{
        // Exact rolling window at one-second resolution, bounded by the number
        // of distinct server-defined failure categories, not by request count.
        private readonly int[] values=new int[900];
        private long second;
        private int count;
        internal int Read(long now){
            if(now-second>=values.Length){Array.Clear(values);count=0;second=now;}
            while(second<now){
                var index=(int)(++second%values.Length);
                count-=values[index];values[index]=0;
            }
            return count;
        }
        internal void Increment(long now){
            Read(now);
            values[second%values.Length]++;count++;
        }
    }
    internal RelayHealth(string? directory){
        path=Path.Combine(directory??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RelayHubData"),"connections-v1.json");
        try{
            if(File.Exists(path)){
                using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                if(file.Length>65536)throw new InvalidDataException();
                var saved=JsonSerializer.Deserialize<ConnectionView[]>(file)??[];
                long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                foreach(var e in saved.TakeLast(Limit))
                    if(e!=null&&e.At>now-Retain&&e.At<=now&&e.Ip is {Length:<=45}&&e.Role is "Host" or "Guest"
                       &&e.Room is {Length:<=24}&&e.Event is {Length:<=60}&&e.Seconds>=0)entries.Enqueue(e);
                dirty=entries.Count!=saved.Length;
            }
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException){storageError=true;}
        Measure();
        timer=new(_=>Tick(),null,1000,1000);
    }
    internal void Received(int length)=>Interlocked.Add(ref downloaded,length);
    internal void Sent(int length)=>Interlocked.Add(ref uploaded,length);
    private void Measure(){
        long now=Environment.TickCount64;
        if(previous!=0&&now-previous<500)return;
        long elapsed=now-previous;
        try{
            process.Refresh();
            memory=process.WorkingSet64;
            long ticks=process.TotalProcessorTime.Ticks;
            cpu=previousCpu<0||elapsed<=0?-1:Math.Round(Math.Clamp((ticks-previousCpu)*100d/
                (TimeSpan.TicksPerMillisecond*elapsed*Environment.ProcessorCount),0,100),1);
            previousCpu=ticks;
        }catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){
            cpu=-1;previousCpu=-1;memory=0;
        }
        if(previous!=0){
            if(elapsed>5000){up.Clear();down.Clear();}
            void Push(Queue<long> series,long n){
                if(series.Count>=60)series.Dequeue();
                series.Enqueue((long)Math.Round(n*1000d/elapsed));
            }
            Push(up,Interlocked.Exchange(ref uploaded,0));
            Push(down,Interlocked.Exchange(ref downloaded,0));
        }
        previous=now;
    }
    private void Tick(){
        if(!Monitor.TryEnter(io))return;
        try{
            if(disposed)return;
            lock(gate){
                Measure();
                Trim(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                Prune(Environment.TickCount64);
            }
            if(Environment.TickCount64-lastWrite>=5000)Save();
        }finally{Monitor.Exit(io);}
    }
    private void Trim(long now){
        while(entries.Count>0&&(entries.Count>Limit||entries.Peek().At<=now-Retain)){
            entries.Dequeue();dirty=true;
        }
    }
    private void Save(){
        ConnectionView[] rows;
        lock(gate){
            if(!dirty)return;
            rows=entries.ToArray();dirty=false;
        }
        lastWrite=Environment.TickCount64;
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path+".tmp",JsonSerializer.SerializeToUtf8Bytes(rows));
            File.Move(path+".tmp",path,true);
            lock(gate)storageError=false;
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){
            lock(gate){storageError=true;dirty=true;}
        }
    }
    internal void Connection(PlayerLink p,string room,string role,string reason,bool ended=false){
        lock(gate){
            long at=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            entries.Enqueue(new(at,p.Ip,room,role,reason,(int)Math.Max(0,(Environment.TickCount64-p.Born)/1000),
                p.LastPing is double ms?Math.Round(ms,1):null));
            dirty=true;Trim(at);
            if(ended)latency.Remove(p.Id);
        }
    }
    internal void Ping(PlayerLink p,string role,double? ping){
        lock(gate){
            if(ping is not double ms||!double.IsFinite(ms)||ms<0){latency.Remove(p.Id);return;}
            latency.TryGetValue(p.Id,out var prior);
            bool spike=prior.samples>=3&&ms>=prior.average+60&&ms>=prior.average*2;
            string label=$"{p.Ip} · {role}";
            string? warning=spike?$"{label} · Spike {ms:0} ms (usual {prior.average:0})":
                ms>=150?$"{label} · High ping {ms:0} ms":null;
            latency[p.Id]=(label,prior.samples==0?ms:prior.average*.8+ms*.2,Math.Min(100,prior.samples+1),warning);
        }
    }
    private static readonly string[] Scored={"Relay timeout","Relay I/O error","Unexpected disconnect","Send timeout","Upgrade failed","Handshake timeout"};
    internal void Failure(string cause,string? droppedIp=null){
        lock(gate){
            long now=Environment.TickCount64;
            if(!failures.TryGetValue(cause,out var counter))failures[cause]=counter=new();
            counter.Increment(now/1000);
            if(droppedIp==null)return;
            if(!drops.TryGetValue(droppedIp,out var recent)){
                if(drops.Count>=1024) drops.Remove(drops.MinBy(k=>k.Value.Last()).Key);
                drops[droppedIp]=recent=new();
            }
            if(recent.Count==100)recent.Dequeue();
            recent.Enqueue(now);
        }
    }
    private void Prune(long now){
        foreach(var pair in drops){
            while(pair.Value.TryPeek(out var stamp)&&now-stamp>=Window)pair.Value.Dequeue();
            if(pair.Value.Count==0)drops.Remove(pair.Key);
        }
    }
    internal HealthView Read(bool live){
        lock(gate){
            long now=Environment.TickCount64;
            Prune(now);
            var causes=failures.Select(f=>new FailureView(f.Key,f.Value.Read(now/1000)))
                .Where(f=>f.Count>0).OrderByDescending(f=>f.Count).ThenBy(f=>f.Cause).ToArray();
            var warnings=new List<string>();
            if(storageError)warnings.Add("Connection history storage unavailable");
            if(cpu>=85)warnings.Add($"High process CPU · {cpu:0}%");
            var frequent=drops.Where(d=>d.Value.Count>=3).OrderByDescending(d=>d.Value.Count).ToArray();
            foreach(var d in frequent.Take(12))warnings.Add($"{d.Key} · {d.Value.Count} network drops in 15 min");
            var slow=latency.Values.Where(p=>p.alert!=null).ToArray();
            foreach(var p in slow.Take(12))warnings.Add(p.alert!);
            int errors=causes.Where(f=>Scored.Contains(f.Cause)).Sum(f=>f.Count);
            int pingLoss=latency.Count==0?0:(int)Math.Ceiling(30d*slow.Length/latency.Count);
            int transport=Math.Min(35,errors*5);
            int repeat=frequent.Length==0?0:10;
            int load=cpu>=95?25:cpu>=85?15:0;
            int score=100-pingLoss-transport-repeat-load;
            var reasons=new List<string>();
            if(pingLoss>0)reasons.Add($"Ping −{pingLoss}");
            if(transport>0)reasons.Add($"Relay errors −{transport}");
            if(repeat>0)reasons.Add("Drops −10");
            if(load>0)reasons.Add($"CPU −{load}");
            string summary=!live?"Hosting paused":reasons.Count>0?string.Join(" · ",reasons):
                latency.Count==0?"No active ping samples":"No current issues";
            return new(live?score:-1,summary,cpu,memory,up.ToArray(),down.ToArray(),
                warnings.ToArray(),causes,entries.Reverse().ToArray());
        }
    }
#if DEBUG
    internal static void Check(){
        static void Require(bool condition,string name){
            if(!condition)throw new InvalidDataException("Health check failed: "+name);
        }
        var dir=Directory.CreateTempSubdirectory("relay-health-check-");
        try{
            var counter=new Counter();
            counter.Increment(1);counter.Increment(1);counter.Increment(2);
            Require(counter.Read(900)==3&&counter.Read(901)==1&&counter.Read(902)==0,"15 minute expiry");
            var player=new PlayerLink("192.0.2.22");
            using(var h=new RelayHealth(dir.FullName)){
                Require(h.Read(false).Score==-1,"paused");
                foreach(var value in new[]{25,26,24})h.Ping(player,"Guest",value);
                Require(!h.Read(true).Alerts.Any(a=>a.Contains(player.Ip)),"normal latency");
                h.Ping(player,"Guest",95);
                Require(h.Read(true).Alerts.Any(a=>a.Contains("Spike")),"relative spike");
                h.Ping(player,"Guest",150);
                Require(h.Read(true).Score<=70,"high latency");
                h.Connection(player,"Example","Guest","Disconnected",true);
                Require(!h.Read(true).Alerts.Any(a=>a.Contains(player.Ip)),"removed on disconnect");
                for(int i=0;i<2;i++)h.Failure("Unexpected disconnect",player.Ip);
                Require(!h.Read(true).Alerts.Any(a=>a.Contains("drops")),"below threshold");
                h.Failure("Unexpected disconnect",player.Ip);
                h.Failure("Room unavailable");
                var view=h.Read(true);
                Require(view.Score<=75&&view.Summary.Contains("Drops")&&view.Failures.Length==2&&
                    view.Alerts.Any(a=>a.Contains(player.Ip)&&a.Contains("3 network drops")),"repeat disconnect and cause reporting");
                lock(h.gate)h.Prune(Environment.TickCount64+Window);
                Require(!h.Read(true).Alerts.Any(a=>a.Contains("drops")),"repeat alert expiry");
                for(int i=0;i<75;i++)h.Connection(player,"Room "+i,"Guest","Relay connected");
                Require(h.Read(true).Connections.Length==Limit,"bounded history");
            }
            using(var h=new RelayHealth(dir.FullName)){
                var restored=h.Read(false).Connections;
                Require(restored.Length==Limit&&restored[0].Room=="Room 74"&&restored[^1].Room=="Room 15","history across restarts");
                lock(h.gate)h.Trim(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+Retain);
                Require(h.Read(true).Connections.Length==0,"history expiry");
            }
            Console.WriteLine("PASS health score, spikes and high ping, disconnect attribution, failure expiry and bounded 7-day history");
        }finally{dir.Delete(true);}
    }
#endif
    public void Dispose(){
        timer.Dispose();
        lock(io){if(disposed)return;disposed=true;Save();process.Dispose();}
    }
}



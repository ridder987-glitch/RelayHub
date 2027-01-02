using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;

internal sealed partial class RoomServer
{
    // One private, read-only stream per enrolled device. No tokens, IPs,
    // names, codes or player identifiers are included in its events.
    private sealed record WatchEvent(string epoch,long id,string kind,int count,bool live,int rooms,int players,bool lockdown);
    private readonly string epoch=Guid.NewGuid().ToString("N");
    private long sequence;
    private readonly Dictionary<string,Channel<WatchEvent>> watches=new();
    private readonly Queue<(long at,WatchEvent item)> recent=new();

    // Shared with the room lock. Network writes always happen outside it.
    private WatchEvent CurrentWatch(string kind,int count=0)=>new(epoch,sequence,kind,count,Hosting,rooms.Count+groups.Count,online,Lockdown);
    private void PublishWatch(string kind,int count=0){
        if(!Tls)return;
        ++sequence;
        var item=CurrentWatch(kind,count);
        recent.Enqueue((Now,item));
        while(recent.Count>0&&(recent.Count>96||Now-recent.Peek().at>120000))recent.Dequeue();
        foreach(var channel in watches.Values)channel.Writer.TryWrite(item);
    }

    private async Task MonitorRequest(HttpContext c,string key,string auth){
        var method=c.Request.Method;
        if(method=="POST"||method=="DELETE"){
            bool enable=method=="POST";
            if(enable&&!admin.Phones.Authorized(key,auth)){await Error(c,401,"login_required");return;}
            if(!enable&&!admin.Phones.CanMonitor(key)){await Reply(c,200,new{ok=true});return;}
            if(!admin.Phones.WithinBudget()){await Error(c,429,"busy");return;}
            try{
                if(!admin.Phones.SetMonitoring(key,auth,enable)){await Error(c,401,"login_required");return;}
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){
                await Error(c,503,"storage");return;
            }
            if(!enable)lock(gate)if(watches.Remove(key,out var prior))prior.Writer.TryComplete();
            await Reply(c,200,new{ok=true});return;
        }
        if(method!="GET"||!admin.Phones.CanMonitor(key)){await Error(c,403,"monitor_disabled");return;}
        var stream=Channel.CreateBounded<WatchEvent>(new BoundedChannelOptions(128){
            FullMode=BoundedChannelFullMode.DropOldest,SingleReader=true
        });
        lock(gate){
            if(disposing)return;
            if(watches.Remove(key,out var previous))previous.Writer.TryComplete();
            watches[key]=stream;
            if(c.Request.Headers["X-Watch-Epoch"]==epoch&&long.TryParse(c.Request.Headers["X-Watch-After"],out var id))
                foreach(var stored in recent)
                    if(stored.item.id>id&&Now-stored.at<120000)stream.Writer.TryWrite(stored.item);
            stream.Writer.TryWrite(CurrentWatch("status"));
        }
        try{
            c.Response.ContentType="application/x-ndjson";
            while(!c.RequestAborted.IsCancellationRequested&&admin.Phones.CanMonitor(key)){
                WatchEvent message;
                using(var heartbeat=CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted)){
                    heartbeat.CancelAfter(TimeSpan.FromSeconds(20));
                    try{message=await stream.Reader.ReadAsync(heartbeat.Token);}
                    catch(OperationCanceledException) when(!c.RequestAborted.IsCancellationRequested){
                        lock(gate)message=stream.Reader.TryRead(out var queued)?queued:CurrentWatch("status");
                    }
                }
                if(!admin.Phones.CanMonitor(key))break;
                lock(gate)if(!watches.TryGetValue(key,out var current)||current!=stream)break;
                using var write=CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted);
                write.CancelAfter(8000);
                await c.Response.WriteAsync(JsonSerializer.Serialize(message)+"\n",write.Token);
                await c.Response.Body.FlushAsync(write.Token);
            }
        }catch(Exception e) when(e is OperationCanceledException or IOException or ChannelClosedException){}
        finally{
            lock(gate)if(watches.TryGetValue(key,out var active)&&active==stream)watches.Remove(key);
        }
    }
}


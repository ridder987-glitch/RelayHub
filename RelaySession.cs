using System.Net.WebSockets;
using Microsoft.AspNetCore.Http;

internal sealed partial class RoomServer
{
    sealed class RelayState {
        public bool Paired,Negotiated;
        public long Until;
        public readonly Leg?[] Slots=new Leg?[2];
    }
    // A Leg belongs to exactly one HTTP upgrade. Identity, not just role,
    // guards all callbacks so an old generation cannot affect its replacement.
    sealed class Leg(int role,bool opted) {
        public readonly int Role=role;
        public readonly bool Opted=opted;
        public WebSocket? Socket;
        public readonly TaskCompletionSource<Leg> Partner=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly CancellationTokenSource Stop=new();
        public bool Announced;
        public Task Closing=Task.CompletedTask;
        Task write=Task.CompletedTask;
        // Called under gate. Each socket has a single writer, first its own
        // ready event and then the peer's sequential forwarding loop.
        public Task Send(ReadOnlyMemory<byte> data,WebSocketMessageType kind){
            Stop.CancelAfter(5000);
            return write=Socket!.SendAsync(data,kind,true,Stop.Token).AsTask();
        }
        public void Sent()=>Stop.CancelAfter(Timeout.Infinite);
        public void Finish(int code)=>Closing=Drain(code);
        async Task Drain(int code){
            try{
                await write.ConfigureAwait(false);
                if(Socket?.State is WebSocketState.Open or WebSocketState.CloseReceived){
                    using var timeout=new CancellationTokenSource(1500);
                    // Wait for the peer close before cancelling the outstanding receive.
                    // Cancelling it immediately would reset TCP and discard queued TLS records.
                    await Socket.CloseAsync((WebSocketCloseStatus)code,"",timeout.Token).ConfigureAwait(false);
                }
            }catch(Exception e) when(e is WebSocketException or TimeoutException or IOException or OperationCanceledException or InvalidOperationException){}
            finally{await Stop.CancelAsync();}
        }
    }

    static void Detach(Room room,int code){
        var slots=room.Relay.Slots;
        for(int i=0;i<2;i++){
            var old=slots[i];slots[i]=null;
            old?.Finish(code);
        }
    }
    static void EndRelay(Room room){
        Detach(room,1000);
    }

    async Task Relay(HttpContext c,string id,string token){
        string ip=c.Connection.RemoteIpAddress!.ToString();
        string session=c.Request.Headers["X-3DS-Session"].ToString();
        bool resume=session=="resume";
        Room? room;
        int error=0;
        Leg? leg=null;
        lock(gate){
            Sweep();
            if(!rooms.TryGetValue(id,out room)||token.Length==0||stopping||Policy.IsBanned(ip))error=403;
            else{
                var state=room.Relay;
                int role=token==room.Host?0:token==room.Guest?1:-1;
                if(role<0||resume&&(!state.Paired||!state.Negotiated))error=403;
                else if(resume&&state.Until!=0&&state.Until<=Now)error=410;
                else if(!resume&&state.Until!=0)error=403;
                else if(state.Slots[role]!=null)error=409;
                else if(!resume&&role==1&&Now>=room.Reserved)error=403;
                else{
                    bool opted=resume||session=="v2";
                    leg=state.Slots[role]=new Leg(role,opted);
                    if(role==0)room.Hosting=true;else room.Visiting=true;
                }
            }
        }
        if(leg==null||room==null){
            if(error!=409){ReportAttackSignal(ip);Health.Failure("Relay access denied");Policy.Report(ip,"Relay access denied");}
            await Error(c,error,"relay_denied");return;
        }
        var relay=room.Relay;
        bool Current()=>relay.Slots[leg.Role]==leg;
        // A delayed upgrade or send continuation must not re-open an expired hold.
        bool Active(){
            if(!Current())return false;
            if(relay.Until==0 || Now<relay.Until)return true;
            Remove(room,"Recovery expired");return false;
        }
        bool host=leg.Role==0;
        var player=host?room.Owner:room.Visitor!;
        var ct=leg.Stop.Token;
        var sessionHistory=history;
        bool retry=true,failed=true;
        string reason="Upgrade failed";
        try{
            var socket=await c.WebSockets.AcceptWebSocketAsync();
            lock(gate){
                leg.Socket=socket;
                if(!Active())return;
                player.Attach(c);
                if(host)UpdateFields(room,c.Request);
                if(!resume){
                    room.Connected++;
                    Health.Connection(player,room.Info.Name,host?"Host":"Guest","Relay connected");
                    PublishWatch("joined",1);
                }
                if(relay.Slots[1-leg.Role] is {Socket:not null} other){
                    if(!resume)relay.Negotiated=leg.Opted&&other.Opted;
                    leg.Partner.TrySetResult(other);
                    other.Partner.TrySetResult(leg);
                }
            }
            reason="Unexpected disconnect";
            byte[] buf=new byte[4097];
            var first=socket.ReceiveAsync(buf.AsMemory(),ct).AsTask();
            void Closed(){
                int code=(int?)socket.CloseStatus??1005;
                retry=code is 1012 or 1013 or 4001 or 1006;
                if(code is 1000 or 1001 or 1005){reason="Disconnected";failed=false;}
                else if(!retry)reason="Policy close";
            }
            if(await Task.WhenAny(leg.Partner.Task,first)==first){
                if((await first).MessageType==WebSocketMessageType.Close){Closed();return;}
                // The second upgrade may already have emitted HTTP 101 but its
                // continuation has not yet registered the socket under gate.
                lock(gate)if(relay.Slots[1-leg.Role]==null){reason="Data before ready";retry=false;return;}
                await leg.Partner.Task.WaitAsync(TimeSpan.FromSeconds(5),ct);
            }
            var peer=await leg.Partner.Task;
            reason="Handshake timeout";
            Task announcement;
            lock(gate){
                if(!Active())return;
                byte[] message=!relay.Negotiated?ReadyFrame:host&&room.Code==null?
                    "{\"event\":\"ready\",\"resume\":true,\"fields\":true}"u8.ToArray():
                    "{\"event\":\"ready\",\"resume\":true}"u8.ToArray();
                announcement=leg.Send(message,WebSocketMessageType.Text);
            }
            await announcement;
            leg.Sent();
            lock(gate){
                if(!Active())return;
                leg.Announced=true;
                if(peer.Announced){
                    room.Owner.LastData=room.Visitor!.LastData=Now;
                    if(!relay.Paired){
                        online+=2;history.Relay();history.Online(online);
                    }
                    relay.Paired=true;relay.Until=0;
                    PublishWatch("rooms");Sample(room);
                    Log(room.Info.Name+(resume?"   /   Relay resumed":"   /   Relay connected"));
                    leg.Ready.TrySetResult();peer.Ready.TrySetResult();
                }
            }
            await leg.Ready.Task.WaitAsync(ct);
            long window=Now;int count=0;
            const int max=4096;
            for(;;){
                int len=0;
                ValueWebSocketReceiveResult msg;
                reason="Unexpected disconnect";
                do{
                    if(first!=null){msg=await first;first=null;}
                    else msg=await socket.ReceiveAsync(buf.AsMemory(len),ct);
                    if(msg.MessageType==WebSocketMessageType.Close){Closed();return;}
                    len+=msg.Count;
                    if(len>max){reason="Oversized relay frame";retry=false;ReportAttackSignal(ip);Policy.Report(ip,reason);return;}
                    long now=Now;
                    if(now-window>=1000){window=now;count=0;}
                    if(++count>180){reason="Relay flood limit";retry=false;ReportAttackSignal(ip);Policy.Report(ip,reason);return;}
                }while(!msg.EndOfMessage);
                Task write;
                lock(gate){
                    if(!Current())return;
                    if(msg.MessageType==WebSocketMessageType.Text){
                        if(relay.Negotiated&&ConsumeFields(room,buf.AsMemory(0,len),host&&room.Code==null))continue;
                        reason="Invalid relay frame";retry=false;Policy.Report(ip,reason);return;
                    }
                    if(len<1){reason="Short relay frame";retry=false;ReportAttackSignal(ip);Policy.Report(ip,reason);return;}
                    player.LastData=Now;
                    Health.Received(len);
                    reason="Relay I/O error";
                    write=peer.Send(buf.AsMemory(0,len),WebSocketMessageType.Binary);
                }
                await write;
                peer.Sent();
                Health.Sent(len);
                Interlocked.Add(ref room.Bytes,len);
                Interlocked.Add(ref bytes,len);
                Interlocked.Add(ref player.Bytes,len);
                sessionHistory.Relayed(len);
                Interlocked.Increment(ref packets);
            }
        }catch(Exception e)when(e is WebSocketException or TimeoutException or IOException or OperationCanceledException or InvalidOperationException){
            if(reason=="Relay I/O error"&&e is OperationCanceledException)reason="Send timeout";
        }finally{
            lock(gate){
                if(Current()){
                    if(retry&&relay.Paired&&relay.Negotiated&&(relay.Until==0||Now<relay.Until)){
                        if(relay.Until==0){
                            relay.Until=Now+60000;
                            Log(room.Info.Name+"   /   Awaiting relay recovery");
                        }
                        if(!leg.Partner.Task.IsCompleted){
                            relay.Slots[leg.Role]=null;
                            leg.Finish(4001);
                        }else Detach(room,4001);
                    }else Remove(room,reason,origin:reason is "Relay I/O error" or "Send timeout"?null:player,failure:failed);
                }
            }
            await leg.Closing;
            leg.Socket?.Dispose();
        }
    }
}

using System.Drawing.Drawing2D;
using System.Diagnostics;

internal sealed partial class Dashboard:Form
{
    static Color C(int rgb)=>Color.FromArgb((rgb>>16)&255,(rgb>>8)&255,rgb&255);
    static readonly Color White=C(0xEFF5FF), Grey=C(0x9EAEC4), Mint=C(0x5EE8C5), Blue=C(0x80B8FF), Pink=C(0xF8A7AD);
    readonly Dictionary<(int,bool),Font> fonts=new();
    Font F(int size,bool bold=false){
        if(!fonts.TryGetValue((size,bold),out var f))
            fonts[(size,bold)]=f=new Font(bold?"Segoe UI Semibold":"Segoe UI",size,FontStyle.Regular,GraphicsUnit.Pixel);
        return f;
    }
    class ActionButton:Button{
        public bool Primary;
        public Color Accent=White;
        public ActionButton(){FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Cursor=Cursors.Hand;DoubleBuffered=true;}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;var dash=Parent as Dashboard;
            var bg=dash?.Background??Parent?.BackColor??C(0x0B111B);
            g.Clear(bg);
            bool hover=ClientRectangle.Contains(PointToClient(MousePosition))&&Enabled;
            var line=dash?.Line??C(0x253448);
            var fill=!Enabled?line:Primary?Mint:C(0x1B2A3E);
            var edge=Color.Transparent;
            if(Enabled && dash!=null && this==dash.emergency)
                fill=dash.IsLocked?C(0x12644F):C(0xAE2032);
            if(hover)fill=Mix(fill,White,.15f);
            Box(g,0,0,Width-1,Height-1,7*DeviceDpi/96f,fill,Focused?White:edge);
            var bounds=ClientRectangle;
            var ink=!Enabled?Grey:Primary?bg:Accent;
            const TextFormatFlags flags=TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g,Text,Font,bounds,ink,flags);
        }
    }
    readonly ActionButton emergency=new(){Text="Lockdown",AccessibleName="Emergency lockdown"};
    bool IsLocked=>background?remote?.Lockdown==true:server?.Lockdown==true;
    readonly ActionButton start=new(),test=new(){Primary=true},end=new(){Accent=Pink},
        prev=new(),next=new();
    readonly bool external;
    readonly Tray? tray;
    Administration? admin;
    string? adminError;
    readonly int port;
    readonly bool background;
    
    bool polling, connected;
    BootState? remote;
    string NetworkText=>remote?.Network??network?.Status??"";
    TimeSpan Elapsed=>TimeSpan.FromMilliseconds(background?remote?.Uptime??0:server?.Uptime??0);
    readonly EventWaitHandle? wake, running;
    NetworkWatch? network;
    string certificate="",lastNetwork="";
    long nextCheck;
    bool recovered, closeRequested;
    Task<string>? currentTest;
    RoomServer? server;
    bool pending,testing,closing;
    readonly System.Windows.Forms.Timer tick=new(){Interval=500};
    readonly Stopwatch uptime=new();
    readonly double[] speeds=new double[90];
    readonly CancellationTokenSource shutdown=new();
    Snapshot stats=new([],0,0,0,[]);
    long lastBytes,lastTime;
    int page;
    string? selected;
    string note;
    Color noteColor=Grey;
    float DpiScale=>DeviceDpi/96f;
    float ScaleFactor=>DpiScale;
    int W=>(int)Math.Round(ClientSize.Width/ScaleFactor);
    int H=>ClientUnits-BannerHeight;
    int Rows=>Math.Max(1,(H-447)/41);
    internal bool IsRunning=>background?connected&&remote?.Live==true:server?.Hosting==true;
    public Dashboard(bool external,int port,EventWaitHandle? wake=null,EventWaitHandle? running=null,
                     bool paused=false,bool recovered=false){
        this.external=external;
        this.port=port;this.wake=wake;this.running=running;this.recovered=recovered;
        background=external&&port==RoomServer.DefaultPort&&BootHost.Present;
        
        
        note=external?"Server stopped. Press Start server to accept HTTPS connections.":"Run a two-player test to verify discovery, direct fallback and the relay.";
        Text="RelayHub";
        BackColor=Background;ForeColor=White;DoubleBuffered=true;
        AutoScaleMode=AutoScaleMode.None;
        StartPosition=FormStartPosition.CenterScreen;
        MinimumSize=new Size((int)(990*ScaleFactor),(int)(667*ScaleFactor));
        ClientSize=new Size((int)(1120*ScaleFactor),(int)(744*ScaleFactor));
        tray=new Tray(this);
        if(!background){
            try{admin=new Administration(external);stats=admin.Stopped();}
            catch(Exception e){adminError=e.Message;note="Unable to load local policy. "+adminError;noteColor=Pink;}
        }
        PrepareViews();
        start.Text="Start server";
        end.Text="Close room";prev.Text="‹";next.Text="›";
        prev.AccessibleName="Previous page";next.AccessibleName="Next page";
        start.Click+=async (_,_)=>await ToggleAsync();
        emergency.Click+=async (_,_)=>{
            if(pending||testing||!emergency.Enabled)return;
            bool restore=IsLocked;
            var prompt=restore?"End lockdown and allow new multiplayer sessions? Disconnected players will need to rejoin.":
                "Block new games and disconnect all relay players now? Phone administration stays available. Lockdown survives restarts until you restore hosting. Direct peer games may continue.";
            if(MessageBox.Show(this,prompt,restore?"Restore hosting":"Emergency lockdown",MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            if(restore!=IsLocked||!emergency.Enabled)return;
            await EmergencyAsync(!restore);
        };
        test.Primary=!external;
        test.Click+=async (_,_)=>{
            if(!external){await RunCheck();return;}
            string setup=Path.Combine(AppContext.BaseDirectory,"RelayHubSetup.exe");
            if(File.Exists(setup))System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(setup){UseShellExecute=true});
            else MessageBox.Show(this,"Run RelayHub Setup to change the port, hostname or automatic startup.","RelayHub");
        };
        end.Click+=async(_,_)=>{
            var r=stats.Rooms.FirstOrDefault(r=>r.Id==selected);
            if(r!=null&&MessageBox.Show(this,r.Status=="Direct"?"Remove "+r.Name+" from discovery? Direct play will continue.":"Close "+r.Name+"? Any relay session in this room will disconnect.",
                Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes){
                if(background)await Request("kick "+r.Id);
                else server?.Kick(r.Id);
                RefreshStatus();
            }
        };
        next.Click+=(_,_)=>{page++;selected=null;RefreshStatus();};
        prev.Click+=(_,_)=>{page--;selected=null;RefreshStatus();};
        Controls.AddRange([start,test,emergency,end,prev,next]);
        PrepareManager();
        Resize+=(_,_)=>Arrange();
        DpiChanged+=(_,_)=>Arrange();
        tick.Tick+=async(_,_)=>{
            if(wake?.WaitOne(0)==true){
                tray.Restore();
            }
            if(background&&!pending&&!polling)await Request("status");
            if(!IsDisposed)RefreshStatus();
        };
        Arrange();RefreshStatus();
        Shown+=async(_,_)=>{
            tick.Start();
            if(background)await Request("status");
            else if(!paused)await ToggleAsync();
            else if(external&&admin?.Phones.Enabled==true)await ApplyPhoneSetting("list");
        };
    }
    readonly SemaphoreSlim requests=new(1,1);
    async Task Request(string command){
        if(shutdown.IsCancellationRequested)return;
        await requests.WaitAsync();
        polling=true;
        try{
            remote=await BootHost.Send(command,shutdown.Token);
            connected=true;
            stats=remote.Stats;
            if(command!="status"||noteColor!=Pink||remote.Error!=null||note.StartsWith("Waiting for boot")){
                note=remote.Error??"Windows boot task connected. Closing this window leaves the background server running.";
                noteColor=remote.Error==null?Grey:Pink;
            }
            if(!remote.Live){lastTime=lastBytes=0;Array.Clear(speeds);}
        }catch(Exception) when(!shutdown.IsCancellationRequested){
            connected=false;remote=null;stats=new([],0,0,0,[]);
            note="Waiting for boot task. Retrying the local connection…";noteColor=Pink;
        }catch(Exception) when(shutdown.IsCancellationRequested){}
        finally{polling=false;requests.Release();if(!IsDisposed)RefreshStatus();}
    }
    void Arrange(){
        void Set(Button b,int x,int y,int w,int h,int size=14){
            int D(int n)=>(int)Math.Round(n*ScaleFactor);
            b.SetBounds(D(x),D(y+BannerHeight),D(w),D(h));b.Font=F(D(size),true);
        }
        Set(manager,W-280,H-56,246,33,14);
        Set(test,W-349,19,122,39);Set(start,W-219,19,78,39);Set(emergency,W-133,19,103,39);
        int edge=W-380;
        Set(end,edge-118,H-127,101,32);
        Set(prev,edge-195,H-127,31,32,21);
        Set(next,edge-158,H-127,31,32,21);
        LayoutViews(Set);
        RefreshStatus();
    }
    void RefreshStatus(){
        if(external && (nextCheck<=Environment.TickCount64 || lastNetwork!=NetworkText)){
            certificate=CertificateStatus.Describe();nextCheck=Environment.TickCount64+60000;
            lastNetwork=NetworkText;
        }
        if(server!=null)stats=server.Inspect();
        else if(admin!=null)stats=admin.Stopped();
        tray?.SetStatus(IsLocked?"Emergency lockdown":IsRunning?$"Hosting   •   {stats.Rooms.Length} rooms   •   {stats.Admin?.Players.Length??0} players":"Hosting stopped");
        long time=(long)Elapsed.TotalMilliseconds;
        if(time<lastTime||stats.Bytes<lastBytes){lastTime=lastBytes=0;Array.Clear(speeds);}
        if(time-lastTime>=400){
            Array.Copy(speeds,1,speeds,0,speeds.Length-1);
            speeds[^1]=(stats.Bytes-lastBytes)*1000.0/(time-lastTime);
            lastTime=time;lastBytes=stats.Bytes;
        }
        UpdateViews();
        bool available=adminError==null&&!pending&&!testing&&(!background||connected);
        start.Enabled=available&&!IsLocked;
        emergency.Enabled=available&&(background||server!=null);
        emergency.Text=IsLocked?"Restore":"Lockdown";
        emergency.AccessibleName=IsLocked?"Restore hosting":"Emergency lockdown";
        test.Enabled=(external||server!=null&&!IsLocked)&&!pending&&!testing;
        start.Text=pending?"Wait":IsLocked?"Locked":IsRunning?"Stop":"Start";
        if(external&&!pending&&noteColor!=Pink&&Panel?.Enabled==true){
            note=IsRunning?"Hosting and phone access are active.":"Hosting paused. Phone access is available to start it again.";
        }
        test.Text=external?"Server setup":testing?"Testing…":"Test relay";
        Invalidate();
    }
    async Task EmergencyAsync(bool enable){
        if(pending||testing||adminError!=null)return;
        pending=true;RefreshStatus();
        try{
            if(background)await Request(enable?"lockdown":"restore");
            else{
                if(server==null)throw new InvalidOperationException("Server unavailable.");
                server.SetLockdown(enable);
                lastBytes=lastTime=0;Array.Clear(speeds);
                noteColor=Grey;
                note=enable?"Emergency lockdown active.":"Hosting restored.";
            }
        }catch(Exception e){note=e.Message;noteColor=Pink;}
        finally{pending=false;RefreshStatus();if(closeRequested)BeginInvoke(Close);}
    }
    internal async Task ToggleAsync(){
        if(pending||testing||adminError!=null||IsLocked)return;
        pending=true;RefreshStatus();
        try{
            if(background){await Request(IsRunning?"stop":"start");return;}
            if(server?.PhoneEnabled==true){
                server.SetHosting(!server.Hosting);lastBytes=lastTime=0;Array.Clear(speeds);
                noteColor=Grey;return;
            }
            if(server!=null){
                running?.Reset();network?.Dispose();network=null;
                var old=server;server=null;uptime.Reset();
                await old.DisposeAsync();
                stats=new([],0,0,0,[]);Array.Clear(speeds);
                note="Server stopped. No new connections are accepted.";noteColor=Grey;
            }else{
                var instance=new RoomServer(port,external,controls:admin);
                try{await instance.StartAsync();}
                catch{await instance.DisposeAsync();throw;}
                server=instance;lastBytes=lastTime=0;uptime.Restart();
                if(!closeRequested)running?.Set();
                if(external)network=new NetworkWatch(instance.Record);
                instance.NetworkStatus=()=>network?.Status??"";
                if(recovered){instance.Record("Restarted after unexpected exit.");recovered=false;}
                note=external?"HTTPS listener active. Outside connectivity requires a separate test.":"Only this PC can connect. Run a test to simulate a host and a guest.";
                noteColor=Grey;
            }
        }catch(Exception e){note=e.Message;noteColor=Pink;}
        finally{pending=false;RefreshStatus();if(closeRequested)BeginInvoke(Close);}
    }
    internal async Task<string> RunCheck(){
        if(server==null||testing||pending||external)return "Local server required";
        testing=true;note="Testing discovery, direct connection fallback and two-way traffic…";noteColor=Blue;
        RefreshStatus();
        try{currentTest=SelfTest.RunAsync(server.Port,shutdown.Token);note=await currentTest;noteColor=Mint;}
        catch(Exception ex){note=ex.Message;noteColor=Pink;}
        finally{testing=false;currentTest=null;RefreshStatus();}
        return note;
    }
    protected override async void OnFormClosing(FormClosingEventArgs e){
        if(closing){base.OnFormClosing(e);return;}
        if(e.CloseReason==CloseReason.WindowsShutDown){
            running?.Reset();network?.Dispose();shutdown.Cancel();base.OnFormClosing(e);return;
        }
        e.Cancel=true;
        if(pending){closeRequested=true;return;}
        closeRequested=false;
        if(!background&&stats.Rooms.Any(r=>!r.Game.StartsWith("test-"))&&
           MessageBox.Show(this,"Stop the server and close all rooms?",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        pending=true;running?.Reset();tick.Stop();network?.Dispose();shutdown.Cancel();RefreshStatus();
        try{
            if(currentTest!=null){try{await currentTest;}catch(Exception ex){Debug.WriteLine(ex);}}
            if(server!=null)await server.DisposeAsync();
        }catch(Exception ex){Debug.WriteLine(ex);}
        finally{closing=true;BeginInvoke(Close);}
    }
    protected override void Dispose(bool disposing){
        if(disposing){tray?.Dispose();admin?.Dispose();tick.Dispose();shutdown.Dispose();foreach(var f in fonts.Values)f.Dispose();}
        base.Dispose(disposing);
    }
    protected override void OnMouseDown(MouseEventArgs e){
        base.OnMouseDown(e);
        int y=(int)(e.Y/ScaleFactor)-BannerHeight-309;
        if(view!=HealthPage&&!LoginPage&&y>=0&&y<Rows*41&&e.X/ScaleFactor>30&&e.X/ScaleFactor<W-380){
            selected=RowKey(page*Rows+y/41);RefreshStatus();
        }
    }
    static void Box(Graphics g,float x,float y,float w,float h,float r,Color fill,Color edge){
        using var p=new GraphicsPath();float d=2*r;
        p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);
        p.AddArc(x+w-d,y+h-d,d,d,0,90);p.AddArc(x,y+h-d,d,d,90,90);p.CloseFigure();
        using var b=new SolidBrush(fill);g.FillPath(b,p);
        if(edge.A!=0){using var pen=new Pen(edge);g.DrawPath(pen,p);}
    }
    static string Volume(double bytes)=>bytes>=1048576?$"{bytes/1048576:0.0} MiB":bytes>=1024?$"{bytes/1024:0.0} KiB":$"{bytes:0} B";
    protected override void OnPaint(PaintEventArgs e){
        base.OnPaint(e);
        var g=e.Graphics;g.ScaleTransform(ScaleFactor,ScaleFactor);g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var fmt=new StringFormat{FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter,LineAlignment=StringAlignment.Center};
        void Label(string t,int x,int y,int size,Color color,bool bold=false,int width=950,bool center=false){
            using var b=new SolidBrush(color);fmt.Alignment=center?StringAlignment.Center:StringAlignment.Near;
            g.DrawString(t,F(size,bold),b,new RectangleF(x,y,width,size+10),fmt);
        }
        void Stroke(int x,int y,int x2,int y2,Color c){using var p=new Pen(c);g.DrawLine(p,x,y,x2,y2);}
        void Dot(int x,int y,int r,Color c){using var b=new SolidBrush(c);g.FillEllipse(b,x-r,y-r,2*r,2*r);}
        int w=W,h=H,right=w-360,edge=right-20;
        var live=IsRunning;
        {
        // Linked handheld screens.
        Box(g,30,21,46,46,12,C(0x153C3E),C(0x235057));
        Box(g,40,30,26,14,3,Mint,Mint);Box(g,40,47,26,10,3,Mint,Mint);
        Stroke(45,52,51,52,Background);Stroke(48,49,48,55,Background);
        Dot(60,51,1,Background);Dot(57,53,1,Background);
        Label("RelayHub",89,13,23,White,true);
        Dot(96,58,4,IsLocked?Pink:live?Mint:Grey);
        Label((IsLocked?"Locked":live?"Listening":"Stopped")+"   /   "+(external?$"All interfaces   ·   HTTPS :{port}":$"Local only   ·   127.0.0.1:{port}"),105,46,14,Grey);
        if(external){
            Label(NetworkText==""?"Network checks paused":NetworkText,398,18,13,live?Blue:Grey,true,w-750);
            bool ok=certificate.StartsWith("TLS expires in ") &&
                int.TryParse(certificate.Split(' ')[3],out var days) && days>30;
            Label(certificate,398,43,13,ok?Grey:Pink,false,w-750);
        }
        Stroke(30,78,w-30,78,Line);
        }
        if(view==HealthPage){
            DrawHealth(g,Label,Stroke,Dot);
            DrawFooter();
            return;
        }
        int span=(w-45)/4;
        string[] labels=["Active rooms","Relaying rooms","Total joins","Data relayed"];
        string[] nums=[stats.Rooms.Length.ToString(),stats.Rooms.Count(r=>r.Status=="Relaying").ToString(),stats.Joins.ToString(),Volume(stats.Bytes)];
        bool networkStats=view==3&&!traffic;
        bool protectionStats=view is 2 or 5 && stats.Admin?.Protection!=null;
        double? mean=null;
        if(networkStats&&Chosen is HistoryPeriod chosen){
            mean=Mean(chosen);
            labels=["Peak relay players","Average relay ping","Ping quality","Direct / relay"];
            nums=[PeakText(chosen),Latency(mean),Quality(mean).Name,chosen.PeakTracked?$"{chosen.Direct:N0}  /  {chosen.Relays:N0}":"—"];
        }else if(protectionStats){
            var p=stats.Admin!.Protection;
            labels=["Low events","Medium events","Critical events","Auto-lockdown"];
            nums=[$"{p.Low:N0}",$"{p.Medium:N0}",$"{p.Critical:N0}",p.Enabled?"On":"Off"];
        }else if(view==1){
            var active=Players.Where(p=>p.State=="Relaying").ToArray();
            mean=active.Average(p=>p.Ping);
            labels=["Playing via relay","Live average ping","Ping quality","Data relayed"];
            nums=[active.Length.ToString(),Latency(mean),Quality(mean).Name,Volume(stats.Bytes)];
        }
        for(int i=0;i<4;i++){
            int x=30+span*i;
            Box(g,x,141,span-15,74,10,PanelBg,Line);
            Label(labels[i],x+15,146,13,Grey,true);
            Color color=(networkStats||view==1)&&i is 1 or 2?Quality(mean).Color:i==1?Mint:White;
            if(protectionStats)color=i switch{0=>Blue,1=>C(0xFFCF85),2=>Pink,_=>nums[3]=="On"?Mint:Grey};
            Label(nums[i],x+14,169,nums[i].Length>12?20:27,color,true,span-39);
            if(!networkStats&&!protectionStats&&i==3 && nums[i].Length<9){
                double high=Math.Max(1,speeds.Max());
                using var trace=new Pen(Mint,1.6f);
                for(int j=1;j<90;j++)g.DrawLine(trace,x+span-119+j,195-(int)(speeds[j-1]*35/high),x+span-118+j,195-(int)(speeds[j]*35/high));
            }
        }
        Box(g,30,231,edge-30,h-310,11,PanelBg,Trim);
        if(view==0){
        Label("Room browser",47,241,18,White,true);
        Label("ROOM",48,278,11,Grey,true);
        Label("ACCESS",edge-361,278,11,Grey,true);
        Label("STATE",edge-234,278,11,Grey,true);
        Label("AGE",edge-95,278,11,Grey,true);
        Stroke(31,307,edge-1,307,Line);
        var rows=stats.Rooms.Skip(page*Rows).Take(Rows).ToArray();
        if(rows.Length==0){
            int cx=(30+edge)/2,mid=308+(h-453)/2;
            using var arcs=new Pen(Blue,2.2f);
            for(int k=10;k<26;k+=7){g.DrawArc(arcs,cx-k,mid-30-k,k*2,k*2,-43,86);g.DrawArc(arcs,cx-k,mid-30-k,k*2,k*2,137,86);}
            Dot(cx,mid-30,4,Mint);
            Label(IsLocked?LockdownTitle:live?"Waiting for a host":"Server offline",31,mid+2,17,White,true,edge-32,true);
            Label(IsLocked?LockdownDetail:live?"A room will appear here when a player hosts.":"Start the server to accept rooms.",31,mid+29,14,Grey,false,edge-32,true);
        }
        for(int i=0;i<rows.Length;i++){
            var r=rows[i];int y=309+i*41;
            if(r.Id==selected)Box(g,35,y,edge-40,40,5,C(0x223D52),Line);
            Label(r.Name,48,y-1,14,White,true,edge-415);
            Label(r.Game,48,y+17,11,Grey,false,edge-415);
            Label(r.Mode,edge-361,y+8,13,Grey);
            Label($"{r.Status}  {r.Players}/{r.Capacity}",edge-234,y+8,13,r.Status=="Relaying"?Mint:Blue,true);
            Label(TimeSpan.FromSeconds(r.Seconds).ToString(@"hh\:mm\:ss"),edge-95,y+8,13,Grey);
            Stroke(45,y+40,edge-14,y+40,Line);
        }
        }else if(LoginPage)DrawLogin(Label,Stroke);
        else DrawDirectory(g,Label,Stroke,Dot);
        Stroke(31,h-142,edge-1,h-142,Line);
        if(!LoginPage)Label($"Page {page+1} of {PageCount}",47,h-123,13,Grey);
        Box(g,right,231,330,h-310,11,PanelBg,Trim);
        if(!DrawAside(g,Label,Stroke)){
        Label("Activity",right+16,241,18,White,true);
        Label("Uptime   "+Elapsed.ToString(@"dd\.hh\:mm\:ss"),right+153,244,13,Grey);
        Stroke(right+1,272,w-31,272,Line);
        int n=0;
        foreach(var line in stats.Events.Take((h-370)/47)){
            int y=281+n++*47;
            Label(line[..8],right+16,y,11,Blue,true);
            Label(line[12..],right+16,y+17,13,White,false,296);
        }
        if(n==0)Label("No activity yet",right+16,287,14,Grey);
        }
        DrawFooter();
        void DrawFooter(){
            Box(g,30,h-60,w-60,41,8,C(0x101D2B),Line);
            Dot(49,h-39,4,noteColor);
            Label(Footer,61,h-52,14,noteColor==Pink||History.Warning!=null?Pink:Grey,false,w-364);
        }
    }
}



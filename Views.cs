using System.Net;
using System.Net.Sockets;

internal sealed partial class Dashboard
{
    // View 5 is the nested security log. Preserve the existing routes for automation.
    static readonly int[] Routes=[0,1,2,3,4,HealthPage,6];
    readonly ActionButton[] tabs=new[]{"Rooms","Players","Security","Statistics","Uptime","Health","Settings"}
        .Select(t=>new ActionButton{Text=t}).ToArray();
    readonly ActionButton[] periods=new[]{"Daily","Weekly","Monthly"}.Select(t=>new ActionButton{Text=t}).ToArray();
    readonly ActionButton kick=new(){Text="Kick",Accent=Pink},ban=new(){Text="Ban IP…",Accent=Pink},
        lift=new(){Text="Unban",Accent=Mint},logs=new(){Text="View log"};
    readonly ActionButton metricSwitch=new();
    bool traffic;
    int view,period;
    PlayerView[] Players=>stats.Admin?.Players??[];
    BanEntry[] Bans=>stats.Admin?.Bans??[];
    string[] Alerts=>stats.Admin?.Alerts??[];
    HistoryView History=>stats.Admin?.History??HistoryView.Empty;
    HistoryPeriod[] Periods=>period switch {0=>History.Daily,1=>History.Weekly,_=>History.Monthly};
    int Count=>view switch{0=>stats.Rooms.Length,1=>Players.Length,2=>Bans.Length,3=>Periods.Length,
        4=>History.Sessions.Length,6=>Devices.Length,HealthPage=>HealthCount,_=>Alerts.Length};
    int PageCount=>Math.Max(1,(Count+Rows-1)/Rows);
    string? RowKey(int index)=>view switch{0=>stats.Rooms.ElementAtOrDefault(index)?.Id,
        1=>Players.ElementAtOrDefault(index)?.Id,2=>Bans.ElementAtOrDefault(index)?.Ip,
        3=>Periods.ElementAtOrDefault(index)?.Start.ToString("yyyy-MM-dd"),6=>Devices.ElementAtOrDefault(index)?.Id,_=>null};
    HistoryPeriod? Chosen=>Periods.FirstOrDefault(row=>row.Start.ToString("yyyy-MM-dd")==selected)??Periods.ElementAtOrDefault(page*Rows);
    PlayerView? CurrentPlayer=>Players.FirstOrDefault(p=>p.Id==selected);
    string Footer=>noteColor==Pink||testing?note:IsLocked?LockdownTitle+". "+LockdownDetail:History.Warning??(view switch{
        1=>"Relay ping to server    ·    Good below 75 ms    ·    Fair from 75 to under 150 ms    ·    High at 150 ms or more",
        2=>"An IP ban affects everyone sharing the address. Temporary bans expire automatically.",
        3=>traffic?"Local calendar periods. Weeks begin Monday. Joins include guest reservations.":
            "Select a period. Peak counts simultaneous relay players. Direct play is reported by hosts and has no server ping.",
        4=>"Uptime counts time spent listening. Interrupted sessions end at the last saved checkpoint.",
        5=>"Recent events are grouped by address. The rotating log records UTC timestamps.",
        6=>Panel?.Problem??(!external?"Open the HTTPS desktop shortcut to manage phone access.":note),
        HealthPage=>HealthFooter,
        _=>note});
    static string Duration(long seconds)=>seconds switch{
        >=86400=>$"{seconds/86400}d {seconds/3600%24}h {seconds/60%60}m",
        >=3600=>$"{seconds/3600}h {seconds/60%60}m",
        >=60=>$"{seconds/60}m {seconds%60}s",_=>$"{seconds}s"};
    static string Latency(double? ping)=>ping switch{null=>"—",<1=>"<1 ms",_=>$"{ping:0} ms"};
    static (string Name,Color Color) Quality(double? ping)=>ping switch{
        null=>("No data",Grey),<75=>("Good",Mint),<150=>("Fair",C(0xFFCB70)),_=>("High",Pink)};
    static double? Mean(HistoryPeriod row)=>row.PingSamples==0?null:row.PingMicros/(1000d*row.PingSamples);
    static string PeakText(HistoryPeriod row)=>row.PeakTracked?row.Peak.ToString("N0"):"—";
    static string Percentage(long value,long total)=>total<=0?"—":(value/(double)total).ToString("0.#%");

    internal void SwitchView(int index,int chart=0){
        view=index;period=chart;page=0;selected=null;showPhones=false;Arrange();
    }
#if DEBUG
    internal async Task CheckControls(){
        if(external||admin==null)throw new InvalidOperationException("Local tests only");
        await EmergencyAsync(true);
        await ToggleAsync();
        if(!IsLocked||IsRunning||start.Enabled||!emergency.Enabled||emergency.Text!="Restore")throw new Exception("Lockdown UI failed");
        await EmergencyAsync(false);
        if(IsLocked||!IsRunning||!start.Enabled||!emergency.Enabled||emergency.Text!="Lockdown")throw new Exception("Restore UI failed");
        Console.WriteLine("PASS desktop lockdown and restore, blocked ordinary Start");
        await Moderate("ban 192.0.2.45 15");
        await Moderate("ban 192.0.2.80 0");
        if(Bans.Length!=2||Alerts.Length<2)throw new Exception("Missing ban controls");
        selected=Bans[0].Ip;RefreshStatus();
        if(!lift.Enabled||!lift.Visible)throw new Exception("Unban button disabled");
        CheckProtection();
        WindowState=FormWindowState.Minimized;
        await Task.Delay(200);
        if(Visible)throw new Exception("Tray minimization failed");
        tray!.Restore();
        await Task.Delay(150);
        if(!Visible||WindowState==FormWindowState.Minimized)throw new Exception("Tray restore failed");
        Console.WriteLine("PASS ban controls, minimize to tray and restore");
    }
#endif
    void PrepareViews(){
        PreparePhoneSettings();
        PrepareHealth();
        metricSwitch.Click+=(_,_)=>{traffic=!traffic;RefreshStatus();};
        foreach(var b in tabs)b.Click+=(_,_)=>SwitchView(Routes[Array.IndexOf(tabs,b)]);
        foreach(var b in periods)b.Click+=(_,_)=>SwitchView(3,Array.IndexOf(periods,b));
        protect.Click+=(_,_)=>ShowProtection();
        logs.Click+=(_,_)=>SwitchView(view==5?2:5);
        kick.Click+=async(_,_)=>{
            var p=CurrentPlayer;if(p==null)return;
            string detail=p.Role=="Guest"&&p.State=="Reserved"?"This cancels the reservation.":p.Role.StartsWith("Guest ")?"The other players can keep playing.":"This closes the room and ends its relay.";
            if(MessageBox.Show(this,$"Kick the {p.Role.ToLowerInvariant()} in {p.Room}?\n\n{detail}",
                Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                await Moderate("player "+p.Id);
        };
        lift.Click+=async(_,_)=>{
            string? ip=selected;
            if(ip!=null && MessageBox.Show(this,$"Allow connections from {ip} again?",Text,
                MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes)await Moderate("unban "+ip);
        };
        ban.Click+=async(_,_)=>{
            string? ip=view==1?CurrentPlayer?.Ip:null;
            if(view==1&&ip==null)return;
            string? command=BanDialog(ip);
            if(command!=null)await Moderate(command);
        };
        Controls.AddRange([..tabs,..periods,kick,ban,lift,logs,protect,metricSwitch]);
    }
    async Task Moderate(string command){
        if(pending||testing||closing)return;
        pending=true;RefreshStatus();
        try{
            if(background)await Request(command);
            else if(admin!=null){admin.Execute(command,server);note="Moderation updated.";noteColor=Grey;}
            selected=null;
            if(command.StartsWith("ban "))SwitchView(2);
        }catch(Exception e){note=e.Message;noteColor=Pink;}
        finally{pending=false;RefreshStatus();if(closeRequested)BeginInvoke(Close);}
    }
    string? BanDialog(string? ip){
        using var dlg=new Form{Text="Ban IP address",BackColor=Background,ForeColor=White,StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,ShowInTaskbar=false,MaximizeBox=false,MinimizeBox=false,Icon=Icon,
            AutoScaleMode=AutoScaleMode.None};
        int D(int x)=>(int)Math.Round(x*ScaleFactor);
        dlg.ClientSize=new Size(D(432),D(264));
        void Put(Control c,int x,int y,int w,int h){
            c.Font=F(D(15));c.SetBounds(D(x),D(y),D(w),D(h));dlg.Controls.Add(c);
        }
        Put(new Label{Text="IPv4 address"},24,20,200,24);
        Put(new Label{Text="Duration"},237,20,163,24);
        var address=new TextBox{Text=ip??"",ReadOnly=ip!=null,MaxLength=15,BackColor=PanelBg,ForeColor=White};
        var duration=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,BackColor=PanelBg,ForeColor=White,FlatStyle=FlatStyle.Flat};
        duration.Items.AddRange(["15 minutes","1 hour","24 hours","7 days","Permanent"]);duration.SelectedIndex=1;
        Put(address,24,50,193,30);Put(duration,237,50,171,30);
        Put(new Label{Text="Anyone sharing this address will lose access to listings and relays. Direct games already in progress can continue.",ForeColor=Grey},24,99,384,86);
        var cancel=new ActionButton{Text="Cancel",DialogResult=DialogResult.Cancel};
        var apply=new ActionButton{Text="Ban address",Accent=Pink};
        Put(cancel,169,201,99,39);Put(apply,279,201,129,39);dlg.CancelButton=cancel;
        string? result=null;
        apply.Click+=(_,_)=>{
            string input=address.Text.Trim();
            if(!IPAddress.TryParse(input,out var a)||a.AddressFamily!=AddressFamily.InterNetwork||a.ToString()!=input){
                MessageBox.Show(dlg,"Enter a complete IPv4 address.");return;
            }
            int minutes=new[]{15,60,1440,10080,0}[duration.SelectedIndex];
            if(minutes==0&&MessageBox.Show(dlg,$"Permanently ban {input}?",Text,MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            result=$"ban {input} {minutes}";dlg.DialogResult=DialogResult.OK;
        };
        return dlg.ShowDialog(this)==DialogResult.OK?result:null;
    }
    void LayoutViews(Action<Button,int,int,int,int,int> set){
        int edge=W-380;
        int step=(W-50)/tabs.Length;
        for(int i=0;i<tabs.Length;i++)set(tabs[i],30+i*step,90,step-10,37,14);
        LayoutHealth(set);
        for(int i=0;i<periods.Length;i++)set(periods[i],edge-276+i*87,240,80,32,13);
        set(protect,edge-290,240,151,32,13);
        set(logs,edge-128,240,111,32,13);
        set(metricSwitch,edge-258,H-127,158,32,13);
        set(phoneList,edge-204,240,184,32,13);
        set(passwordButton,51,H-131,164,39,15);
        ArrangeLogin();
        set(revoke,edge-232,H-127,133,32,13);
        set(allowPhone,W-342,452,294,37,14);
        set(disablePhones,W-342,502,294,37,14);
        set(kick,edge-199,H-127,77,32,14);
        set(lift,edge-199,H-127,77,32,14);
        set(ban,edge-112,H-127,95,32,14);
        int offset=view is 1 or 2?203:view==0?122:9;
        set(prev,edge-offset-73,H-127,31,32,21);
        set(next,edge-offset-36,H-127,31,32,21);
    }
    void UpdateViews(){
        page=Math.Clamp(page,0,PageCount-1);
        if(selected!=null&&!Enumerable.Range(page*Rows,Rows).Any(i=>RowKey(i)==selected))selected=null;
        if(view==3&&selected==null)selected=RowKey(page*Rows);
        metricSwitch.Visible=view==3;
        metricSwitch.Text=traffic?"View connections":"Traffic and uptime";
        bool allowed=!pending&&!testing&&adminError==null&&(!background||connected);
        UpdatePhoneSettings(allowed);
        UpdateHealth();
        for(int i=0;i<tabs.Length;i++){
            tabs[i].Primary=Routes[i]==(view==5?2:view);
            tabs[i].Text=i switch{1=>$"Players  ·  {Players.Length}",2 when Bans.Length>0=>$"Security  ·  {Bans.Length}",2=>"Security",_=>tabs[i].Text};
            tabs[i].Invalidate();
        }
        for(int i=0;i<periods.Length;i++){
            periods[i].Visible=view==3;periods[i].Primary=i==period;periods[i].Invalidate();
        }
        protect.Visible=view is 2 or 5;protect.Enabled=allowed&&stats.Admin?.Protection!=null;
        logs.Visible=view is 2 or 5;logs.Text=view==5?"Back to bans":"View log";
        end.Text=view==0&&stats.Rooms.Any(r=>r.Id==selected&&r.Status=="Direct")?"Unlist room":"Close room";
        end.Visible=view==0;kick.Visible=view==1;lift.Visible=view==2;ban.Visible=view is 1 or 2;
        end.Enabled=kick.Enabled=lift.Enabled=allowed&&selected!=null;
        ban.Enabled=allowed&&(view==2||selected!=null);
        prev.Enabled=page>0;next.Enabled=page<PageCount-1;
    }
}


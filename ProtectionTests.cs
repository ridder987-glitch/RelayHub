#if DEBUG
// Synthetic inputs only. No listener, network traffic, waiting or production state.
internal static class ProtectionTests
{
    sealed class Clock
    {
        internal long Ticks=60000, Utc=1800000000000;
        internal void Advance(long ms){Ticks+=ms;Utc+=ms;}
    }

    static RoomServer Create(Administration admin, Clock clock)
    {
        admin.Protection.Ticks=()=>clock.Ticks;
        admin.Protection.Utc=()=>clock.Utc;
        return new RoomServer(41828,localTls:true,controls:admin);
    }

    static void Check(bool ok,string label)
    {
        if(!ok)throw new InvalidOperationException(label);
    }

    static void Burst(RoomServer server,int count,int address=1)
    {
        string ip="192.0.2."+address;
        for(int i=0;i<count;i++)server.ReportAttackSignal(ip);
    }

    static void Step(RoomServer server,Clock clock,long ms=1000)
    {
        clock.Advance(ms);
        server.ProtectionTick();
    }

    static void Severe(RoomServer server,Clock clock)
    {
        for(int bucket=0;bucket<3;bucket++){
            for(int ip=1;ip<=4;ip++)Burst(server,30,ip+4*bucket);
            for(int second=1;second<=10;second++){
                Check(server.Hosting&&!server.Lockdown,"Lockdown before three complete buckets");
                Step(server,clock);
            }
        }
        Check(server.Lockdown&&!server.Hosting,"Severe sustained incident failed to stop hosting");
    }

    static async Task Preferences()
    {
        var clock=new Clock();
        using var admin=new Administration(false);
        await using var server=Create(admin,clock);
        server.SetHosting(true);
        Check(admin.Protection.Read() is {Enabled:true,Sensitivity:"normal",Recovery:0,Automatic:false,RecoverAt:0,
            Low:0,Medium:0,Critical:0},"Unsafe default protection settings");
        foreach(string cmd in new[]{"protection","protection 1 normal","protection 1 normal 5 more",
            "protection 2 high 15","protection 0 invalid 15","protection 1 normal -1","protection 1 high 1"}){
            try{admin.Execute(cmd,server);throw new Exception("Accepted invalid configuration "+cmd);}
            catch(ArgumentException){}
            Check(admin.Protection.Read() is {Enabled:true,Sensitivity:"normal",Recovery:0},"Partial configuration change");
        }
        admin.Execute("protection 1 low 30",server);
        Check(admin.Protection.Read() is {Enabled:true,Sensitivity:"low",Recovery:30},"Low sensitivity");
        admin.Execute("protection 0 high 15",server);
        for(int bucket=0;bucket<4;bucket++){
            for(int i=1;i<=4;i++)Burst(server,30,i+4*bucket);
            for(int i=0;i<10;i++)Step(server,clock);
        }
        Check(!server.Lockdown&&server.Hosting&&admin.Policy.Bans().Length>0&&admin.Protection.Read().Critical>0,
            "Disabling automatic lockdown should retain alerts and targeted bans");
        using var reloaded=new Administration(false,admin.DirectoryName);
        Check(reloaded.Protection.Read() is {Enabled:false,Sensitivity:"high",Recovery:15},"Settings lost on restart");
        Console.WriteLine("PASS protection defaults, command validation, disabled behavior and persistence");
    }

    static async Task Thresholds()
    {
        var clock=new Clock();
        using var admin=new Administration(false);
        await using var server=Create(admin,clock);
        server.SetHosting(true);
        Burst(server,7);
        Check(admin.Protection.Read().Low==0,"Early alert");
        Burst(server,1);
        Check(admin.Protection.Read().Low==1,"Missing alert at eight");
        Burst(server,15);
        Step(server,clock);
        Check(admin.Policy.Bans().Length==0,"Ban below 24 rejections");
        Burst(server,1);
        Step(server,clock);
        var bans=admin.Policy.Bans();
        Check(bans.Length==1&&bans[0].Ip=="192.0.2.1"&&bans[0].Until.HasValue,"Missing temporary targeted ban");
        Check(admin.Protection.Read() is {Medium:1,Critical:0},"Incorrect escalation");
        for(int second=0;second<45;second++){Burst(server,40);Step(server,clock);}
        Check(!server.Lockdown&&server.Hosting&&admin.Protection.Read().Critical==0,"One source stopped all players");
        Console.WriteLine("PASS thresholds, targeted ban and single-address containment");
    }

    static async Task Distributed()
    {
        var clock=new Clock();
        using var admin=new Administration(false);
        await using var server=Create(admin,clock);
        server.SetHosting(true);
        Burst(server,7);
        for(int i=0;i<31;i++)Step(server,clock);
        Burst(server,1);
        Check(admin.Protection.Read().Low==0,"Expired rejections contributed to alert");
        for(int i=2;i<=31;i++)Burst(server,1,i);
        Check(admin.Protection.Read().Low==0,"Early distributed alert");
        Burst(server,1,32);
        Check(admin.Protection.Read().Low==1,"Missing distributed alert at 32");
        Check(admin.Policy.Bans().Length==0&&server.Hosting,"Distributed low alert disrupted hosting");
        Console.WriteLine("PASS 30-second rolling expiry and distributed alert threshold");
    }

    static async Task Persistence(int recovery)
    {
        var clock=new Clock();
        using var sandbox=new Administration(false);
        long due;
        using(var admin=new Administration(false,sandbox.DirectoryName))
        await using(var server=Create(admin,clock)){
            server.SetHosting(true);
            admin.Execute($"protection 1 normal {recovery}",server);
            Severe(server,clock);
            var view=admin.Protection.Read();
            due=recovery==0?0:clock.Utc+recovery*60000;
            Check(view.Automatic&&view.Critical==1&&view.History.Any()&&view.RecoverAt==due,"Incorrect automatic incident state");
        }
        clock.Ticks=1000; // Simulate a reboot without advancing wall time.
        using(var admin=new Administration(false,sandbox.DirectoryName))
        await using(var server=Create(admin,clock)){
            var view=admin.Protection.Read();
            Check(server.Lockdown&&!server.Hosting&&view.Automatic&&view.RecoverAt==due,"Lockdown lost after restart");
            Check(view.History.Any()&&view.Critical==1,"Missing durable incident history");
            if(recovery==0){
                Step(server,clock,3600000);
                Check(server.Lockdown&&!server.Hosting,"Manual recovery timer bypass");
                server.SetLockdown(false);
            }else{
                Step(server,clock,due-clock.Utc-1);
                Check(server.Lockdown&&!server.Hosting,"Early automatic recovery");
                Step(server,clock,1);
            }
            Check(server.Hosting&&!server.Lockdown&&admin.Protection.Read() is {Automatic:false,RecoverAt:0},"Failed to restore");
            server.SetLockdown(true);
            Step(server,clock,3600000);
            Check(server.Lockdown&&!server.Hosting&&admin.Protection.Read() is {Automatic:false,RecoverAt:0},"Manual lockdown reopened");
            server.SetLockdown(false);
        }
        using(var admin=new Administration(false,sandbox.DirectoryName))
        await using(var server=Create(admin,clock))
            Check(!server.Lockdown&&!admin.Protection.Read().Automatic,"Restore did not persist");
        Console.WriteLine($"PASS sustained incident, restart, recovery ({recovery} min), manual override and restore");
    }

    static async Task Override(string choice)
    {
        var clock=new Clock();
        using var sandbox=new Administration(false);
        using(var admin=new Administration(false,sandbox.DirectoryName))
        await using(var server=Create(admin,clock)){
            server.SetHosting(true);
            admin.Execute("protection 1 normal 5",server);
            Severe(server,clock);
            if(choice=="manual")server.SetLockdown(true);
            else admin.Execute(choice,server);
            Check(server.Lockdown&&admin.Protection.Read() is {Automatic:false,RecoverAt:0},"Manual hold not set");
            admin.Execute("protection 1 normal 5",server);
        }
        using(var admin=new Administration(false,sandbox.DirectoryName))
        await using(var server=Create(admin,clock)){
            Step(server,clock,3600000);
            Check(server.Lockdown&&!server.Hosting&&admin.Protection.Read() is {Automatic:false,RecoverAt:0},
                "Re-enabling automation reopened a manual hold");
            server.SetLockdown(false);
        }
        Console.WriteLine($"PASS timed recovery cancelled by {choice}, persisted through restart");
    }

    static async Task Storage()
    {
        var clock=new Clock();
        using var sandbox=new Administration(false);
        string marker=sandbox.Protection.Marker;
        string folder=Path.GetDirectoryName(marker)!;
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"protection.json"),"{invalid");
        File.WriteAllText(marker,"automatic 1");
        using(var admin=new Administration(false,sandbox.DirectoryName))
        await using(var server=Create(admin,clock)){
            Step(server,clock);
            Check(server.Lockdown&&!server.Hosting&&admin.Protection.Read() is {Enabled:false,Automatic:false},
                "Invalid settings bypassed a durable lockdown");
            server.SetLockdown(false);
            Directory.CreateDirectory(marker);
            try{server.SetLockdown(true);throw new Exception("Storage error hidden");}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
            Check(server.Lockdown&&!server.Hosting,"Storage failure left players connected");
            try{server.SetLockdown(false);throw new Exception("Damaged marker allowed restore");}
            catch(IOException){}
            Check(server.Lockdown&&!server.Hosting,"Storage failure allowed restore");
        }
        Console.WriteLine("PASS invalid settings and unwritable marker fail closed");
    }

    static async Task Sensitivity(string sensitivity,int warn,int ban,int sources)
    {
        var clock=new Clock();
        using var admin=new Administration(false);
        await using var server=Create(admin,clock);
        server.SetHosting(true);
        admin.Execute($"protection 1 {sensitivity} 0",server);
        Burst(server,warn-1);
        Check(admin.Protection.Read().Low==0,"Sensitivity early warning");
        Burst(server,1);
        Check(admin.Protection.Read().Low==1,"Sensitivity missing warning");
        Burst(server,ban-warn-1);
        Step(server,clock);
        Check(admin.Policy.Bans().Length==0,"Sensitivity early ban");
        Burst(server,1);
        Step(server,clock);
        Check(admin.Policy.IsBanned("192.0.2.1"),"Sensitivity missing ban");
        for(int second=2;second<20;second++)Step(server,clock);
        for(int bucket=0;bucket<3;bucket++){
            for(int i=0;i<sources;i++)Burst(server,ban,2+i+bucket*sources);
            for(int second=0;second<10;second++)Step(server,clock);
        }
        Check(server.Lockdown&&admin.Protection.Read().Critical==1,"Sensitivity missing critical event");
        Check(!admin.Protection.Read().History.Any(e=>e.Message.Contains("192.0.2.")),"Address leaked into alert history");
        Console.WriteLine($"PASS {sensitivity} sensitivity thresholds for warnings, bans and lockdown");
    }

    static async Task Evidence(string signal)
    {
        var clock=new Clock();
        using var admin=new Administration(false);
        await using var server=Create(admin,clock);
        server.SetHosting(true);
        for(int bucket=0;bucket<3;bucket++){
            if(signal!="busy")for(int ip=1;ip<=4;ip++)Burst(server,12,ip+4*bucket);
            if(signal is "busy" or "connections")
                for(int i=0;i<160;i++)server.ObserveConnection();
            int interval=signal=="delays"?2000:1000;
            for(int i=0;i<10000;i+=interval)Step(server,clock,interval);
        }
        bool critical=signal is "connections" or "delays";
        Check(server.Lockdown==critical&&server.Hosting!=critical,"Wrong escalation for "+signal);
        Check(admin.Policy.Bans().Length==0,"Ban beneath the per-address threshold");
        if(signal=="busy")Check(admin.Protection.Read() is {Low:0,Medium:0,Critical:0},"Alerts from busy service alone");
        Console.WriteLine($"PASS supporting evidence ({signal}), lockdown={critical}");
    }

    static async Task Deferral()
    {
        var clock=new Clock();
        using var sandbox=new Administration(false);
        using(var admin=new Administration(false,sandbox.DirectoryName))
        await using(var server=Create(admin,clock)){
            server.SetHosting(true);
            admin.Execute("protection 1 normal 5",server);
            Severe(server,clock);
            Step(server,clock,299000);
            for(int ip=1;ip<=4;ip++)
                for(int n=0;n<12;n++)server.ObserveBlocked("198.51.100."+ip);
            Step(server,clock);
            Check(server.Lockdown&&!server.Hosting&&admin.Protection.Read().RecoverAt==clock.Utc+60000,
                "Continuing multi-source activity did not defer recovery");
        }
        using(var admin=new Administration(false,sandbox.DirectoryName))
        await using(var server=Create(admin,clock)){
            Step(server,clock,59999);
            Check(server.Lockdown&&admin.Protection.Read().RecoverAt==clock.Utc+1,"Deferral lost on restart");
            for(int i=0;i<60;i++)server.ObserveBlocked("203.0.113.1");
            Step(server,clock,1);
            Check(server.Hosting&&!server.Lockdown,"One source indefinitely postponed recovery");
        }
        Console.WriteLine("PASS activity deferral survives restart and one peer cannot prolong lockdown");
    }

    static void BanDuration()
    {
        var clock=new Clock();
        using var sandbox=new Administration(false);
        using var security=new Security(sandbox.DirectoryName!,()=>DateTimeOffset.FromUnixTimeMilliseconds(clock.Utc),()=>clock.Ticks);
        const string permanent="192.0.2.1",temporary="192.0.2.2";
        security.Ban(permanent,null);
        Check(security.BanTemporary([permanent,temporary,temporary]).SequenceEqual(new[]{temporary}),
            "Duplicate or permanent ban overwritten");
        clock.Advance(599999);
        Check(security.IsBanned(temporary),"Early ban expiry");
        clock.Advance(1);
        Check(!security.IsBanned(temporary)&&security.IsBanned(permanent),"Incorrect 10-minute expiry");
        Console.WriteLine("PASS 10-minute expiry and permanent ban preservation");
    }

    internal static async Task Run()
    {
        await Preferences();
        await Thresholds();
        await Distributed();
        await Persistence(0);
        await Persistence(5);
        await Override("protection 0 normal 5");
        await Override("protection 1 normal 0");
        await Override("manual");
        await Storage();
        await Sensitivity("low",12,36,6);
        await Sensitivity("normal",8,24,4);
        await Sensitivity("high",5,16,3);
        await Evidence("busy");
        await Evidence("rejections alone");
        await Evidence("connections");
        await Evidence("delays");
        await Deferral();
        BanDuration();
    }
}
#endif

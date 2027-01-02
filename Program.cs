internal static class Program {
    [STAThread]
    static int Main(string[] args){
        if(args.Contains("--provision"))return Hub.Provision(args);
        if(args.Length==0)args=["--https"];
        if(args.Contains("--boot-preflight"))return Preflight().GetAwaiter().GetResult();
        if(args.Contains("--boot"))
            return args.Contains("--https") ? BootHost.Run(CancellationToken.None).GetAwaiter().GetResult() : 2;
        bool headless=args.Contains("--headless")||args.Contains("--test");
        if(headless)return Run(args).GetAwaiter().GetResult();
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
#if DEBUG
        if(args.Contains("--relay-check"))return RoomServer.CheckRecovery(args.Contains("--expiry")).GetAwaiter().GetResult();
        if(args.Contains("--hub-check"))return HubCheck.Run().GetAwaiter().GetResult();
        if(args.Contains("--protection-check")){ProtectionTests.Run().GetAwaiter().GetResult();return 0;}
        if(args.Contains("--phone-check"))return PhoneTests.Run().GetAwaiter().GetResult();
        if(args.Contains("--admin-check")){
            Console.WriteLine(SecurityTests.Run());
            RelayHealth.Check();
            RoomServer.CheckDirectory().GetAwaiter().GetResult();
            if(History.Check()!=0)return 1;
            AdministrationCheck.Run().GetAwaiter().GetResult();return 0;
        }
        if(args.Contains("--network-check")){
            Console.WriteLine(NetworkWatchTests.RunAsync().GetAwaiter().GetResult());return 0;
        }
        if(args.Contains("--boot-check"))return BootHost.Check().GetAwaiter().GetResult();
        if(args.Contains("--paused-check")){
            using var f=new Dashboard(true,41713,paused:true);
            f.ShowInTaskbar=false;f.Opacity=0;
            f.Shown+=async(_,_)=>{
                await Task.Delay(800);
                f.CheckSettingsNavigation();
                using var image=new Bitmap(f.Width,f.Height);
                f.DrawToBitmap(image,new Rectangle(Point.Empty,f.Size));
                image.Save(Path.Combine(AppContext.BaseDirectory,"paused.png"));
                Console.WriteLine(CertificateStatus.Describe());
                if(f.IsRunning)Environment.ExitCode=1;
                f.Close();
            };
            Application.Run(f);return Environment.ExitCode;
        }
        if(args.Contains("--ui-check")){
            using var f=new Dashboard(false,41711);
            f.ShowInTaskbar=false;
            f.Opacity=0;
            f.Shown+=async(_,_)=>{
                void Capture(string name){
                    using var image=new Bitmap(f.ClientSize.Width,f.ClientSize.Height);
                    using var surface=Graphics.FromImage(image);
                    using var full=new Bitmap(f.Width,f.Height);
                    f.DrawToBitmap(full,new Rectangle(Point.Empty,f.Size));
                    Point p=f.PointToScreen(Point.Empty);
                    surface.DrawImageUnscaled(full,f.Left-p.X,f.Top-p.Y);
                    image.Save(Path.Combine(AppContext.BaseDirectory,name+".png"));
                }
                try{
                    await Task.Delay(800);
                    if(!f.IsRunning)throw new Exception("Start failed");
                    Capture("idle");if(args.Contains("--manager-check"))f.ShowManager(true);
                    
                    var result=f.RunCheck();
                    await Task.Delay(2500);Capture("live");
                    f.CheckHealth();
                    f.SwitchView(7);Capture("health");
                    f.SwitchView(7,1);Capture("failures");
                    f.SwitchView(7,2);Capture("connections");
                    f.SwitchView(1);Capture("players");
                    string message=await result;
                    if(!message.StartsWith("Passed"))throw new Exception(message);
                    await Task.Delay(750);Capture("done");
                    f.SwitchView(3);Capture("daily");f.SwitchView(3,1);Capture("weekly");f.SwitchView(3,2);Capture("monthly");
                    f.SwitchView(4);Capture("uptime");
                    f.SwitchView(6);Capture("settings");
                    await f.CheckControls();Capture("security");
                    f.SwitchView(5);Capture("activity");f.SwitchView(0);
                    await f.ToggleAsync();
                    if(f.IsRunning)throw new Exception("Stop failed");
                    await f.ToggleAsync();
                    if(!f.IsRunning)throw new Exception("Restart failed");
                    Console.WriteLine(message+" | Restart passed");
                }catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}
                finally{f.Close();}
            };
            Application.Run(f);return Environment.ExitCode;
        }
#endif
        return Supervisor.Run(args);
    }
    // Verify the task's actual logon can complete TLS with the installed key.
    // This check never binds a public interface or installs a trust anchor.
    private static async Task<int> Preflight(){
        try{
            var file=Hub.Selector;
            await using var server=new RoomServer(41716,localTls:true);
            await server.StartAsync();
            var expected=File.ReadAllText(file).Trim();
            using var client=new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler{
                UseProxy=false,AllowAutoRedirect=false,
                ServerCertificateCustomValidationCallback=(_,cert,_,errors)=>
                    cert!=null&&String.Equals(cert.Thumbprint,expected,StringComparison.OrdinalIgnoreCase)&&
                    (errors&~System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors)==0
            }){Timeout=TimeSpan.FromSeconds(6)};
            using var reply=await client.GetAsync("https://127.0.0.1:41716/");
            return reply.IsSuccessStatusCode?0:3;
        }catch(Exception e){Console.Error.WriteLine(e.GetType().Name);return 1;}
    }
    private static async Task<int> Run(string[] args){
        try{
            int port=RoomServer.DefaultPort;
            int at=Array.IndexOf(args,"--port");
            if(at>=0)port=int.Parse(args[at+1]);
            if(port<1024||port>65535)throw new ArgumentException("Invalid port");
            if(args.Contains("--test") && (args.Contains("--https")||args.Contains("--tls-loopback")))throw new ArgumentException("Use local mode for tests.");
            await using var server=new RoomServer(port,args.Contains("--https"),args.Contains("--tls-loopback"));
            await server.StartAsync();
            Console.WriteLine($"Listening on {(server.Tls?"HTTPS":"HTTP")} {(server.External?"0.0.0.0":"127.0.0.1")}:{port}");
            if(args.Contains("--test")){
                Console.WriteLine(await SelfTest.RunAsync(port,CancellationToken.None));return 0;
            }
            using var stop=new CancellationTokenSource();
            Console.CancelKeyPress+=(s,e)=>{e.Cancel=true;stop.Cancel();};
            int seconds=Array.IndexOf(args,"--seconds");
            if(seconds>=0)stop.CancelAfter(TimeSpan.FromSeconds(int.Parse(args[seconds+1])));
            try{await Task.Delay(-1,stop.Token);}catch(OperationCanceledException){}
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}


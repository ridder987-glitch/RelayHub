using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

// The boot task and the interactive desktop run as the same Windows account.
// Control never uses the multiplayer TCP listener.
internal sealed record BootState(bool Live, long Uptime, Snapshot Stats, string Network, string? Error,PhonePanel? Phones=null,bool Lockdown=false);
internal static class BootHost
{
    static readonly string Name = "RelayHub-Boot-" + WindowsIdentity.GetCurrent().User!.Value;
    internal static bool SignInEnabled(){
        try{
            dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)!;
            scheduler.Connect();
            dynamic task=scheduler.GetFolder(@"\").GetTask("RelayHub Login");
            dynamic def=task.Definition;
            return task.Enabled&&def.Triggers.Item(1).Enabled&&def.Triggers.Item(1).Type==9&&
                string.Equals((string)def.Actions.Item(1).Path,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase);
        }catch(Exception){return false;}
    }
    internal static bool Installed()
    {
        try {
            dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
            scheduler.Connect();
            dynamic task = scheduler.GetFolder(@"\").GetTask("RelayHub");
            dynamic definition = task.Definition;
            return task.Enabled && definition.Triggers.Item(1).Type == 8 &&
                definition.Triggers.Item(1).Enabled &&
                string.Equals((string)definition.Actions.Item(1).Path,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)
                && definition.Actions.Item(1).Arguments == "--boot --https";
        } catch (Exception) { return false; }
    }
    internal static bool Present {
        get {
            try{
                if (!Mutex.TryOpenExisting(@"Global\" + Name, out var handle)) return false;
                handle.Dispose();
                return true;
            }catch(UnauthorizedAccessException){
                // A passwordless boot has a different Windows logon session.
                // Treat an existing but inaccessible guard as already running.
                // The dashboard still authenticates the actual pipe owner.
                return true;
            }
        }
    }

    private static NamedPipeServerStream ControlPipe(string channel){
        // Pin the owner and permissions to the account SID, never the default
        // group or the short-lived boot logon SID. Deny network logons.
        using var identity=WindowsIdentity.GetCurrent();
        var user=identity.User??throw new UnauthorizedAccessException();
        var policy=new PipeSecurity();
        policy.SetAccessRuleProtection(true,false);
        policy.SetOwner(user);
        policy.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),
            PipeAccessRights.FullControl,AccessControlType.Deny));
        policy.AddAccessRule(new PipeAccessRule(user,PipeAccessRights.FullControl,AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(channel,PipeDirection.InOut,1,
            PipeTransmissionMode.Byte,PipeOptions.Asynchronous,0,0,policy);
    }

    internal static async Task<BootState> Send(string action, CancellationToken ct, string? channel = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(8000);
        using var client = new NamedPipeClientStream(".", channel ?? Name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        await client.ConnectAsync(1500, timeout.Token);
        await client.WriteAsync(System.Text.Encoding.ASCII.GetBytes(action + "\n"), timeout.Token);
        using var reader = new StreamReader(client);
        string line = await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("Boot task disconnected.");
        return JsonSerializer.Deserialize<BootState>(line) ?? throw new IOException("Empty status from boot task.");
    }

    internal static async Task<int> Run(CancellationToken stop, string? testChannel = null)
    {
        string channel = testChannel ?? Name;
        using var guard = new Mutex(false, @"Global\" + channel, out bool first);
        if (!first) return 0;
        int port = testChannel == null ? RoomServer.DefaultPort : 41714;
        using var controls=new Administration(testChannel==null);
        RoomServer? server = null;
        NetworkWatch? watch = null;
        async Task Start(bool paused=false)
        {
            if (server != null){if(!paused)server.SetHosting(true);return;}
            var instance = new RoomServer(port, testChannel == null,controls:controls);
            try { await instance.StartAsync(paused); }
            catch { await instance.DisposeAsync(); throw; }
            server = instance;
            if (testChannel == null) watch = new NetworkWatch(instance.Record);
            instance.NetworkStatus=()=>watch?.Status??"";
        }
        async Task Stop()
        {
            watch?.Dispose(); watch = null;
            var old = server; server = null;
            if (old != null) await old.DisposeAsync();
        }

        try {
            await Start();
            while (!stop.IsCancellationRequested) {
                using var pipe = ControlPipe(channel);
                await pipe.WaitForConnectionAsync(stop);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                limit.CancelAfter(7000);
                try {
                    using var reader = new StreamReader(pipe, leaveOpen:true);
                    string? cmd = await reader.ReadLineAsync(limit.Token);
                    string? error = null;
                    try {
                        if (cmd == "start") await Start();
                        else if(cmd is "lockdown" or "restore"){
                            if(server==null)await Start(true);
                            server!.SetLockdown(cmd=="lockdown");
                        }
                        else if(cmd=="stop"){
                            if(server?.PhoneEnabled==true||server?.Lockdown==true)server.SetHosting(false);
                            else await Stop();
                        }
                        else if(cmd?.StartsWith("phones ")==true){
                            controls.Phones.Local(cmd[7..]);
                            if(server==null && controls.Phones.Enabled)await Start(true);
                            if(server?.Hosting==false&&!server.Lockdown&&!controls.Phones.Enabled)await Stop();
                        }
                        else if (cmd?.StartsWith("kick ") == true && (Guid.TryParseExact(cmd[5..],"N",out _) || System.Text.RegularExpressions.Regex.IsMatch(cmd[5..],@"\A[a-f0-9]{12}\z")))
                            server?.Kick(cmd[5..]);
                        else if (cmd != "status") controls.Execute(cmd??"",server);
                    } catch (Exception ex) { error = ex.Message; }
                    var state = new BootState(server?.Hosting==true, server?.Uptime??0,
                        server?.Inspect() ?? controls.Stopped(), watch?.Status ?? "", error,controls.Phones.Local("list"),server?.Lockdown==true);
                    await JsonSerializer.SerializeAsync(pipe, state, cancellationToken:limit.Token);
                    await pipe.WriteAsync(new byte[]{10},limit.Token);
                    await pipe.FlushAsync(limit.Token);
                    // Keep the pipe open until the dashboard has consumed the reply.
                    await reader.ReadLineAsync(limit.Token);
                } catch (IOException) { }
                  catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
            }
        } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
          catch (Exception ex) {
            if (testChannel != null) throw;
            try {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RelayHub");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder,"boot-error.txt"), $"{DateTimeOffset.Now:g} {ex.Message}");
            } catch (Exception) { }
            return 1;
        } finally { await Stop(); }
        return 0;
    }

#if DEBUG
    internal static async Task<int> Check()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        string channel = Name + "-check-" + Guid.NewGuid().ToString("N");
        var task = Run(stop.Token, channel);
        try {
            if (!(await Send("status",stop.Token,channel)).Live) return 1;
            if (await Run(stop.Token,channel) != 0) return 2;
            var policy=new GamePolicy("boot_test",17,6,4,10,true,false,true);
            if((await Send(policy.Command(),stop.Token,channel)).Stats.GamePolicies.Single()!=policy)return 11;
            var sessions=Enumerable.Range(0,4).Select(_=>SelfTest.RunAsync(41714,stop.Token)).ToArray();
            await Task.WhenAll(sessions);
            var status = await Send("status",stop.Token,channel);
            if (!status.Live || status.Stats.Joins < 1) return 3;
            if(status.Stats.Admin?.History.Daily[0] is not {Peak:8,Relays:4,Direct:0,Unconfirmed:0,PingSamples:>=8})return 9;
            Console.WriteLine("PASS four concurrent relay pairs, peak eight, independent of dashboard polling");
            if ((await Send("stop",stop.Token,channel)).Live) return 4;
            if ((await Send("ban 192.0.2.31 60",stop.Token,channel)).Stats.Admin?.Bans.Length!=1)return 6;
            if ((await Send("status",stop.Token,channel)).Stats.GamePolicies.Single()!=policy)return 12;
            if (!(await Send("start",stop.Token,channel)).Live) return 5;
            if((await Send(GamePolicy.Delete(policy.Game,policy.Version),stop.Token,channel)).Stats.GamePolicies.Length!=0)return 13;
            Console.WriteLine("PASS game controls across boot host shutdown and resume");
            if ((await Send("status",stop.Token,channel)).Stats.Admin?.Bans.Length!=1)return 7;
            if ((await Send("status",stop.Token,channel)).Stats.Admin?.History.Monthly[0].Peak!=8)return 10;
            if ((await Send("unban 192.0.2.31",stop.Token,channel)).Stats.Admin?.Bans.Length!=0)return 8;
            Console.WriteLine("PASS background control, duplicate, activity, stop and restart");
        } finally { stop.Cancel(); await task; }
        return 0;
    }
#endif
}


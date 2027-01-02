using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

internal sealed partial class RoomServer
{
    bool disposing;
    long liveSince;
    internal bool Hosting=>!stopping;
    internal long Uptime=>stopping?0:Math.Max(0,Now-Interlocked.Read(ref liveSince));
    internal bool PhoneEnabled=>Tls&&admin.Phones.Enabled;
    internal Func<string>? NetworkStatus;
    internal void SetHosting(bool enable){
        lock(gate){
            if(disposing)throw new InvalidOperationException("Server is closing.");
            if(enable&&locked)throw new InvalidOperationException("Restore hosting explicitly to end lockdown.");
            if(enable==!stopping)return;
            if(!locked)ResetDetection();
            if(enable){
                history=new History(admin.DirectoryName);
                history.Start();
                Interlocked.Exchange(ref liveSince,Now);
                stopping=false;
                Log(External?"HTTPS listening on all IPv4 interfaces.":"Local server ready. Waiting for players.");
                PublishWatch("started");
            }else{
                stopping=true;
                presences.Clear();RemoveGroups(null);
                foreach(var room in rooms.Values.ToArray())Remove(room,"Hosting paused");
                history.Dispose();admin.Invalidate();
                bytes=packets=joins=online=0;events.Clear();
                PublishWatch(locked?"lockdown":"paused");
            }
        }
    }
    void ConfigurePhones(HttpsConnectionAdapterOptions options){
        options.ClientCertificateMode=ClientCertificateMode.AllowCertificate;
        // Client key possession is verified by TLS. Authorization additionally
        // requires a password login, an enrolled key and its active session.
        options.ClientCertificateValidation=(cert,_,_)=>admin.Phones.Accept(cert);
    }
    sealed record PhoneInput(string? Password,string? Name,string? Command,string? Replacement,string? Username);
    readonly SemaphoreSlim phoneRequests=new(4,4);
    readonly Lazy<bool> bootStatus=new(BootHost.SignInEnabled);
    string certificateText="";
    long refreshCert;
    private async Task PhoneRequest(HttpContext c,string ip,string path){
        if(!Tls||!PhoneEnabled||c.Request.Headers.ContainsKey("Origin")){
            await Error(c,404,"not_found");return;
        }
        var cert=c.Connection.ClientCertificate;
        if(cert==null||!admin.Phones.Accept(cert)){
            ReportAttackSignal(ip);admin.Policy.Report(ip,"Phone certificate rejected");
            await Error(c,403,"device_denied");return;
        }
        string key=PhoneAccess.Key(cert),auth=c.Request.Headers.Authorization.ToString();
        if(path=="/admin/watch"){await MonitorRequest(c,key,auth);return;}
        bool post=c.Request.Method=="POST",login=post&&path=="/admin/login",logout=post&&path=="/admin/logout";
        if(!login&&!admin.Phones.Authorized(key,auth,logout)){await Error(c,401,"login_required");return;}
        if(logout){await Reply(c,200,new{ok=true});return;}
        if(!phoneRequests.Wait(0)){await Error(c,429,"busy");return;}
        try{
            string command="status";
            if(post&&(login||path=="/admin/command"||path=="/admin/settings")){
                if(!c.Request.HasJsonContentType()){await Error(c,415,"json_required");return;}
                if(!admin.Phones.WithinBudget()){ReportAttackSignal(ip);await Error(c,429,"busy");return;}
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted);
                deadline.CancelAfter(5000);
                var body=await c.Request.ReadFromJsonAsync<PhoneInput>(Input,deadline.Token);
                if(path=="/admin/settings"){
                    var verified=admin.Phones.Login(ip,key,body?.Password,null,auth);
                    if(verified.Status!=200){
                        ReportAttackSignal(ip);admin.Policy.Report(ip,"Phone settings denied");await Error(c,verified.Status,"denied");return;
                    }
                    if(!admin.Phones.UpdateFromPhone(key,auth,body?.Command??"",body?.Replacement)){
                        await Error(c,403,"denied");return;
                    }
                    admin.Policy.Report(ip,"Phone settings changed");
                    await Reply(c,200,new{ok=true});return;
                }
                if(login){
                    var result=admin.Phones.Login(ip,key,body?.Password,body?.Name,username:body?.Username);
                    if(result.Status!=200){
                        ReportAttackSignal(ip);admin.Policy.Report(ip,result.Status==429?"Phone login throttled":"Phone login rejected");
                        await Error(c,result.Status,"login_failed");return;
                    }
                    admin.Policy.Report(ip,"Phone login");
                    await Reply(c,200,new {ok=true,session=result.Token});return;
                }
                command=body?.Command??"";
            }else if(c.Request.Method!="GET"||path!="/admin/status"){await Error(c,404,"not_found");return;}
            if(!admin.Phones.Authorized(key,auth)){await Error(c,401,"login_required");return;}
            if(command!="status"){
                if(command=="lockdown"||command=="restore")SetLockdown(command=="lockdown");
                else if(command=="start"||command=="stop")SetHosting(command=="start");
                else if(command.StartsWith("kick ")&&(Guid.TryParseExact(command[5..],"N",out _)||System.Text.RegularExpressions.Regex.IsMatch(command[5..],@"\A[a-f0-9]{12}\z")))Kick(command[5..]);
                else admin.Execute(command,this);
                admin.Policy.Report(ip,"Phone action "+command.Split(' ')[0]);
            }
            if(Now>refreshCert){certificateText=CertificateStatus.Describe();refreshCert=Now+60000;}
            var settings=admin.Phones.Local("list");
            var phoneSettings=new{username=settings.Username,allowNew=settings.AllowNew,devices=settings.Devices.Select(
                d=>new{id=d.Id,name=d.Name,added=d.Added,own=d.Key==key})};
            object reply;
            lock(gate)reply=new{live=Hosting,lockdown=Lockdown,uptime=Uptime,stats=Inspect(),network=NetworkStatus?.Invoke()??"",
                serverVersion=typeof(Program).Assembly.GetName().Version?.ToString(3),
                certificate=certificateText,bootEnabled=bootStatus.Value,phoneCount=admin.Phones.Count,phoneSettings};
            await Reply(c,200,reply);
        }catch(Exception ex) when(ex is JsonException or ArgumentException or InvalidOperationException or IOException
                                    or UnauthorizedAccessException or OperationCanceledException){
            if(!c.Response.HasStarted&&!c.RequestAborted.IsCancellationRequested)await Error(c,400,"request_failed");
        }finally{phoneRequests.Release();}
    }
}


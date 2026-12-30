using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Win32;
using System.Security.Principal;
using System.Net;
using System.Text.Json;

internal sealed class Setup:Form
{
    static readonly string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","RelayHub");
    static readonly string app=Path.Combine(home,"RelayHub.exe");
    static readonly string setup=Path.Combine(home,"RelayHubSetup.exe");
    static readonly string desktop=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"RelayHub.lnk");
    static readonly string start=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),"RelayHub.lnk");
    static readonly string state=Path.Combine(home,"installation.json");
    static readonly string sid=WindowsIdentity.GetCurrent().User!.Value;
    const string TaskName="RelayHub Login";
    const string reg=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\RelayHub";
    record Install(string Host,int Port,bool Auto,bool Rule,string[] Files);
    readonly TextBox host=new(){Width=375,PlaceholderText="example.org or 203.0.113.20"};
    readonly NumericUpDown port=new(){Minimum=1024,Maximum=65535,Value=41648,Width=110};
    readonly CheckBox login=new(){Text="Start at sign-in and restart after a crash",AutoSize=true,Checked=true};
    readonly CheckBox firewall=new(){Text="Allow TCP on private networks (requires a Windows admin prompt)",AutoSize=true};
    readonly Button install=new(){Text="Install",Width=170,Height=40};
    readonly Button remove=new(){Text="Uninstall",Width=115,Height=40};
    readonly Label status=new(){Width=510,Height=68};
    Install? prior;
    bool busy;
    static ZipArchive Payload()=>new ZipArchive(typeof(Setup).Assembly.GetManifestResourceStream("payload.zip")??throw new InvalidDataException("Missing installation payload."));
    static string Local(string dir,string relative){
        var full=Path.GetFullPath(relative,dir);
        if(!full.StartsWith(dir+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||relative.Contains(':')||Path.IsPathRooted(relative))
            throw new InvalidDataException("Invalid package path.");
        return full;
    }
    static string[] Extract(string dir){
        using var archive=Payload();
        var files=new List<string>();
        foreach(var entry in archive.Entries){
            var filename=Local(dir,entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(filename)!);
            entry.ExtractToFile(filename,false);
            files.Add(entry.FullName);
        }
        if(!files.Contains("RelayHub.exe")||!files.Any(f=>f.StartsWith("SDK/")))throw new InvalidDataException("Incomplete package.");
        return files.ToArray();
    }
    [STAThread]
    static int Main(string[] args){
        try{
            if(args is ["--verify-extract",var dir]){
                if(Directory.Exists(dir))return 3;
                Extract(Path.GetFullPath(dir));
                return 0;
            }
            ApplicationConfiguration.Initialize();
#if DEBUG
            if(args is ["--preview",var file]){
                using var screen=new Setup(false);
                screen.ShowInTaskbar=false;screen.Opacity=0;
                screen.Shown+=(_,_)=>{
                    using var shot=new Bitmap(screen.Width,screen.Height);
                    screen.DrawToBitmap(shot,new Rectangle(Point.Empty,screen.Size));
                    shot.Save(file,System.Drawing.Imaging.ImageFormat.Png);screen.Close();
                };
                Application.Run(screen);return 0;
            }
#endif
            if(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                throw new Exception("Run this installer normally, without Run as administrator, under the account that will host RelayHub.");
            using var gate=new Mutex(true,@"Local\RelayHubSetup-"+sid,out bool owner);
            if(!owner)throw new Exception("Setup is already open.");
            Application.Run(new Setup(args.Contains("--uninstall")));
            return 0;
        }catch(Exception ex){
            if(!args.Contains("--verify-extract"))MessageBox.Show(ex.Message,"RelayHub Setup");
            return 1;
        }
    }
    Setup(bool uninstall){
        if(File.Exists(state))prior=JsonSerializer.Deserialize<Install>(File.ReadAllText(state));
        Text="RelayHub Setup";
        AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Segoe UI",10);
        ClientSize=new Size(574,552);
        AutoScroll=true;
        FormBorderStyle=FormBorderStyle.FixedDialog; MaximizeBox=false;
        BackColor=Color.FromArgb(17,27,42); ForeColor=Color.White;
        int dy=0;
        void Place(Control c,int y,int x=26){c.Location=new Point(x,y+dy);Controls.Add(c);}
        void Note(string text,int y,int height=27)=>Place(new Label{Text=text,Width=515,Height=height},y);
        Place(new Label{Text="RelayHub",AutoSize=true,Font=new Font("Segoe UI",23,FontStyle.Bold),ForeColor=Color.Aquamarine},15);
        if(!uninstall && prior==null){
            using var reader=new StreamReader(typeof(Setup).Assembly.GetManifestResourceStream("intro.txt")!);
            string[] lines=reader.ReadToEnd().Replace("\r","").Split("\n\n");
            var copy=new Button{Text="Copy prompt",Width=130,Height=34,FlatStyle=FlatStyle.Flat,BackColor=Color.Aquamarine,ForeColor=Color.Black};
            Place(copy,24,415);
            copy.Click+=(_,_)=>{
                try{Clipboard.SetText(lines[1]);copy.Text="Copied";}
                catch(System.Runtime.InteropServices.ExternalException){status.Text="Clipboard busy. Copy the message from 00-START-HERE.txt.";}
            };
            int top=69;
            void IntroLine(string value,bool bold){
                var label=new Label{Text=value,Width=520,AutoSize=false,UseMnemonic=false,ForeColor=bold?Color.Aquamarine:Color.White};
                label.Font=bold?new Font(Font,FontStyle.Bold):Font;
                label.Height=TextRenderer.MeasureText(value,label.Font,new Size(508,int.MaxValue),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height+5;
                Place(label,top);top+=label.Height+4;
            }
            IntroLine(lines[0],true);
            IntroLine(lines[1],false);
            dy=top+12-110;
            int available=(Screen.FromControl(this).WorkingArea.Height-70)*96/DeviceDpi;
            ClientSize=new Size(574,Math.Min(552+dy,Math.Max(360,available)));
        }else Note("Windows server  /  Android admin  /  Developer SDK",67);
        Note("Public hostname or IP address for the server certificate",110);
        Place(host,137);
        var detect=new Button{Text="Detect public IP",Height=31,Width=135,ForeColor=Color.Black,BackColor=Color.White,FlatStyle=FlatStyle.Flat};
        Place(detect,134,410);
        detect.Click+=async(_,_)=>{
            if(MessageBox.Show(this,"Ask api.ipify.org for your public IPv4 address? This sends a standard HTTPS request. You can enter a hostname instead.","Detect public IP",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            install.Enabled=detect.Enabled=remove.Enabled=host.Enabled=false;
            status.Text="Looking up public IPv4 address…";
            try{
                using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(8)};
                string result=(await http.GetStringAsync("https://api.ipify.org/")).Trim();
                if(IsDisposed)return;
                if(!IPAddress.TryParse(result,out var ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)
                    throw new IOException();
                host.Text=ip.ToString();
                status.Text="Check this address before continuing. The lookup does not test port forwarding.";
            }catch(Exception){if(!IsDisposed)status.Text="No address found. Type a public IPv4 address or DNS hostname.";}
            finally{if(!IsDisposed){install.Enabled=detect.Enabled=host.Enabled=true;remove.Enabled=prior!=null;}}
        };
        Note("TCP port     ·     Use the same port on your router",182);
        Place(port,209);
        Place(login,254);Place(firewall,287);
        Note("For remote play, forward this TCP port on your router. Setup does not change router settings. Close any running RelayHub instance before maintenance.",329,76);
        foreach(var b in new[]{install,remove}){b.ForeColor=Color.Black;b.BackColor=Color.White;b.FlatStyle=FlatStyle.Flat;}
        install.BackColor=Color.Aquamarine;
        Place(install,410);Place(remove,410,213);Place(status,464);
        status.Text="Install for the current Windows user in "+home;
        remove.Enabled=prior!=null;
        if(prior!=null){
            host.Text=prior.Host;port.Value=prior.Port;login.Checked=prior.Auto;firewall.Checked=prior.Rule;
            install.Text="Repair / update";
        }
        install.Click+=async(_,_)=>await Run(false);
        remove.Click+=async(_,_)=>await Run(true);
        FormClosing+=(_,e)=>e.Cancel=busy;
        if(uninstall && prior!=null)Shown+=(_,_)=>remove.PerformClick();
    }
    static string Ps(string value)=>"'"+value.Replace("'","''")+"'";
    static Process Launch(string path,string[] args,bool admin=false,bool visible=false){
        var info=new ProcessStartInfo(path){UseShellExecute=admin,WorkingDirectory=home,CreateNoWindow=!visible,
            WindowStyle=visible?ProcessWindowStyle.Normal:ProcessWindowStyle.Hidden};
        if(admin)info.Verb="runas";
        foreach(var s in args)info.ArgumentList.Add(s);
        return Process.Start(info)??throw new IOException("Unable to launch "+path);
    }
    static async Task Command(string path,string[] args,bool admin=false){
        using var proc=Launch(path,args,admin);
        await proc.WaitForExitAsync();
        if(proc.ExitCode!=0)throw new Exception(Path.GetFileName(path)+" exited with code "+proc.ExitCode+".");
    }
    static Task Firewall(int number,bool add){
        string[] common=["advfirewall","firewall",add?"add":"delete","rule","name=RelayHub "+sid+" "+number,"dir=in","program="+app,"protocol=TCP","localport="+number];
        return Command(Path.Combine(Environment.SystemDirectory,"netsh.exe"),add?[..common,"action=allow","profile=private","enable=yes"]:common,true);
    }
    static void Startup(bool enable,bool check=false){
        dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)!;
        service.Connect();
        dynamic folder=service.GetFolder("\\");
        dynamic? existing=null;
        try{existing=folder.GetTask(TaskName);}catch(System.IO.FileNotFoundException){}
        if(existing!=null&&!string.Equals((string)existing!.Definition.Actions.Item(1).Path,app,StringComparison.OrdinalIgnoreCase))
            throw new Exception("An unrelated task named RelayHub Login already exists.");
        if(check)return;
        if(!enable){if(existing!=null)folder.DeleteTask(TaskName,0);return;}
        dynamic d=service.NewTask(0);
        d.Principal.UserId=sid;d.Principal.LogonType=3;d.Principal.RunLevel=0;
        d.Settings.ExecutionTimeLimit="PT0S";d.Settings.MultipleInstances=2;
        d.Settings.RestartInterval="PT1M";d.Settings.RestartCount=5;
        d.Settings.DisallowStartIfOnBatteries=false;d.Settings.StopIfGoingOnBatteries=false;
        dynamic trigger=d.Triggers.Create(9);trigger.UserId=sid;
        dynamic action=d.Actions.Create(0);action.Path=app;action.WorkingDirectory=home;action.Arguments="--https";
        folder.RegisterTaskDefinition(TaskName,d,6,sid,null,3,null);
    }
    static void Links(bool add){
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
        foreach(string path in new[]{desktop,start}){
            dynamic link=shell.CreateShortcut(path);
            if(File.Exists(path)&&!string.Equals((string)link.TargetPath,app,StringComparison.OrdinalIgnoreCase))
                throw new Exception("An unrelated shortcut exists at "+path);
            if(!add){File.Delete(path);continue;}
            link.TargetPath=app;link.Arguments="--https";link.WorkingDirectory=home;link.IconLocation=app+",0";link.Save();
        }
    }
    static void Save(Install config){
        File.WriteAllText(state+".tmp",JsonSerializer.Serialize(config));
        File.Move(state+".tmp",state,true);
    }
    static void RemoveFiles(IEnumerable<string> files){
        foreach(string name in files){
            if(name!="START-HERE.txt" && name!="RelayHub.exe" && name!="RelayHub.apk" && !name.StartsWith("SDK/"))continue;
            string f=Local(home,name);
            File.Delete(f);
            string? dir=Path.GetDirectoryName(f);
            while(dir!=null&&!string.Equals(dir,home,StringComparison.OrdinalIgnoreCase)&&Directory.Exists(dir)&&!Directory.EnumerateFileSystemEntries(dir).Any()){
                Directory.Delete(dir);dir=Path.GetDirectoryName(dir);
            }
        }
    }
    async Task Run(bool deleting){
        if(busy)return;
        busy=true;
        foreach(Control c in Controls)c.Enabled=false;
        status.Enabled=true;
        try{
            if(Process.GetProcessesByName("RelayHub").Length>0)throw new Exception("Close RelayHub from the system tray and try again.");
            if(deleting){
                if(prior==null||MessageBox.Show(this,"Remove the app, bundled files and login task? Server data and certificates will be retained.","Uninstall RelayHub",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
                Startup(false);Links(false);
                if(prior.Rule)await Firewall(prior.Port,false);
                RemoveFiles(prior.Files);
                Registry.CurrentUser.DeleteSubKeyTree(reg,false); File.Delete(state);
                if(string.Equals(Environment.ProcessPath,setup,StringComparison.OrdinalIgnoreCase)){
                    string ps=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
                    using var cleanup=Launch(ps,["-NoProfile","-NonInteractive","-Command","Wait-Process -Id "+Environment.ProcessId+" -ErrorAction SilentlyContinue; Remove-Item -LiteralPath "+Ps(setup)]);
                }else File.Delete(setup);
                busy=false;Close();return;
            }
            var name=host.Text.Trim();int number=(int)port.Value;
            if(number==41647||name.StartsWith('-')||Uri.CheckHostName(name) is not (UriHostNameType.Dns or UriHostNameType.IPv4)||name.Contains('_'))
                throw new Exception("Enter a bare DNS hostname or IPv4 address and an available port other than 41647.");
            using(var socket=new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork,System.Net.Sockets.SocketType.Stream,System.Net.Sockets.ProtocolType.Tcp)){
                socket.ExclusiveAddressUse=true;
                try{socket.Bind(new IPEndPoint(IPAddress.Any,number));}
                catch(System.Net.Sockets.SocketException){throw new IOException("TCP port "+number+" is already in use or unavailable. Choose another port.");}
            }
            foreach(string shortcut in new[]{desktop,start}){
                if(!File.Exists(shortcut))continue;
                dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
                if(!string.Equals((string)shell.CreateShortcut(shortcut).TargetPath,app,StringComparison.OrdinalIgnoreCase))
                    throw new Exception("An unrelated shortcut exists at "+shortcut);
            }
            Startup(login.Checked,true);
            if(prior==null&&Directory.Exists(home)&&Directory.EnumerateFileSystemEntries(home).Any())
                throw new Exception("Destination already contains files without an installation manifest.");
            Directory.CreateDirectory(home);
            string temp=Path.Combine(home,"stage-"+Guid.NewGuid().ToString("N"));
            status.Text="Checking and extracting server files…";
            string[] files;
            try{
                files=await Task.Run(()=>Extract(temp));
                status.Text="Creating or checking your server certificate…";
                await Command(Path.Combine(temp,"RelayHub.exe"),["--provision","--port",number.ToString(),"--host",name]);
                foreach(string f in files){
                    var target=Local(home,f);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(Local(temp,f),target,true);
                }
                if(prior!=null)RemoveFiles(prior.Files.Except(files,StringComparer.OrdinalIgnoreCase));
            }finally{
                if(Directory.Exists(temp)&&Path.GetDirectoryName(Path.GetFullPath(temp))==home)Directory.Delete(temp,true);
            }
            if(!string.Equals(Environment.ProcessPath,setup,StringComparison.OrdinalIgnoreCase))File.Copy(Environment.ProcessPath!,setup,true);
            var config=new Install(name,number,false,prior?.Rule==true && prior.Port==number,files);
            Save(config);
            using(var key=Registry.CurrentUser.CreateSubKey(reg)){
                key.SetValue("DisplayName","RelayHub");key.SetValue("InstallLocation",home);key.SetValue("DisplayIcon",app);
                key.SetValue("UninstallString","\""+setup+"\" --uninstall");key.SetValue("ModifyPath","\""+setup+"\"");
            }
            Links(true); Startup(login.Checked);config=config with{Auto=login.Checked};Save(config);
            if(prior?.Rule==true && (!firewall.Checked || prior.Port!=number))await Firewall(prior.Port,false);
            if(firewall.Checked && (prior?.Rule!=true || prior.Port!=number))await Firewall(number,true);
            Save(config with{Rule=firewall.Checked});
            if(MessageBox.Show(this,"RelayHub is ready. Open Game Manager / Pair phone to link a game, read the guide or find the Android APK.\n\nLaunch the server now?","RelayHub",MessageBoxButtons.YesNo)==DialogResult.Yes)
                Launch(app,["--https"],false,true).Dispose();
            busy=false;Close();
        }catch(Exception ex){
            if(File.Exists(state))prior=JsonSerializer.Deserialize<Install>(File.ReadAllText(state));
            status.Text=ex.Message;
            MessageBox.Show(this,ex.Message+"\n\nReopen Setup to retry or repair.","RelayHub Setup",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }finally{
            busy=false;
            if(!IsDisposed){foreach(Control c in Controls)c.Enabled=true;remove.Enabled=prior!=null;}
        }
    }
}

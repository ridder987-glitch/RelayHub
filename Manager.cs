using System.IO.Compression;
using System.Text.RegularExpressions;
using QRCoder;
internal sealed partial class RoomServer{
    internal void RenewNow()=> (certificates??throw new InvalidOperationException("Start the HTTPS listener first.")).Check(true);
}
internal sealed partial class Dashboard{
    int BannerHeight=>0;
    int ClientUnits=>(int)Math.Round(ClientSize.Height/ScaleFactor);
    Color Background=>C(0x0B111B);
    Color PanelBg=>C(0x121C2B);
    Color Trim=>C(0x253448);
    Color Line=>Trim;
    static Color Mix(Color a,Color b,float f)=>Color.FromArgb((int)(a.R+(b.R-a.R)*f),(int)(a.G+(b.G-a.G)*f),(int)(a.B+(b.B-a.B)*f));
    readonly ActionButton manager=new(){Text="Game Manager  /  Pair phone",Accent=Mint};
    void PrepareManager(){
        Controls.Add(manager);
        manager.Click+=(_,_)=>{
            try{ShowManager();}catch(Exception e){MessageBox.Show(this,e.Message,"RelayHub setup");}
        };
    }
    internal void ShowManager(bool capture=false){
        if(!File.Exists(Hub.Config))throw new InvalidOperationException("Run RelayHub Setup to create your server identity.");
        var cfg=Hub.Settings;
        string pin=Convert.ToHexStringLower(Convert.FromBase64String(Hub.Pin));
        string uri=$"relayhub://pair?host={Uri.EscapeDataString(cfg.Host)}&lan={cfg.Lan}&port={cfg.Listen}&pin={pin}";
        using var dlg=new Form{Text="RelayHub  /  Game Manager",StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(1024,520),AutoScroll=true,BackColor=Background,ForeColor=White,Font=new Font("Segoe UI",10),AutoScaleMode=AutoScaleMode.Dpi,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog};
        T Add<T>(T control,int x,int y,int w,int h)where T:Control{control.SetBounds(x,y,w,h);dlg.Controls.Add(control);return control;}
        void Title(string t,int x,int y)=>Add(new Label{Text=t,Font=new Font("Segoe UI",16,FontStyle.Bold),ForeColor=Mint},x,y,248,40);
        void TextAt(string t,int x,int y,int width,int h=35)=>Add(new Label{Text=t},x,y,width,h);
        Button Btn(string s,int x,int y,int w,Action action){
            var btn=Add(new Button{Text=s,BackColor=PanelBg,FlatStyle=FlatStyle.Flat},x,y,w,38);
            btn.Click+=(_,_)=>{try{action();}catch(Exception ex){MessageBox.Show(dlg,ex.Message,"RelayHub");}};return btn;
        }
        Title("Game library",26,12);
        TextAt($"Public   {cfg.Host}:{cfg.Listen}\nLAN      {cfg.Lan}:{cfg.Listen}",28,56,368,47);
        var list=Add(new ComboBox{AccessibleName="Game and version",DropDownStyle=ComboBoxStyle.DropDownList,DropDownWidth=410},28,110,357,32);
        TextAt("Game ID",28,148,240,24);
        var id=Add(new TextBox{AccessibleName="Game ID",MaxLength=32,PlaceholderText="e.g. sky_racers"},28,173,232,32);
        TextAt("Version",278,148,96,24);
        var ver=Add(new NumericUpDown{AccessibleName="Version",Minimum=1,Maximum=65535},278,173,107,32);
        Title("Game settings",412,12);
        NumericUpDown Limit(string label,int y,int min=0,int max=65535){
            TextAt(label,414,y+3,142,28);
            return Add(new NumericUpDown{AccessibleName=label,Minimum=min,Maximum=max},568,y,90,30);
        }
        CheckBox Toggle(string label,int y)=>Add(new CheckBox{Text=label,Checked=true},414,y,245,32);
        var capacity=Limit("Players per room",65,2,8);
        var rooms=Limit("Total rooms",106);
        var players=Limit("Total players",147);
        TextAt("Set a total to 0 for no limit.",414,183,246,33);
        var hosts=Toggle("Allow new rooms",221);
        var privacy=Toggle("Allow private rooms",260);
        var joins=Toggle("Allow guests to join",299);
        TextAt("Changes apply to new requests. Players already in a room stay connected.",414,346,245,80);
        var feedback=Add(new Label{ForeColor=Mint},414,435,245,74);
        GamePolicy? Rule(GameProfile? p)=>stats.GamePolicies.FirstOrDefault(r=>r.Game==p?.Game&&r.Version==p.Version);
        GamePolicy? loaded=null;
        void Apply(string command){
            if(background){
                if(!connected)throw new InvalidOperationException("Reconnect to the background server first.");
                var result=Task.Run(()=>BootHost.Send(command,shutdown.Token)).GetAwaiter().GetResult();
                if(result.Error!=null)throw new InvalidOperationException(result.Error);
                stats=result.Stats;
            }else{
                if(admin==null)throw new InvalidOperationException("Server configuration is unavailable.");
                admin.Execute(command,server);
                stats=server?.Inspect()??admin.Stopped();
            }
        }
        void CheckVersion(GameProfile? item){
            if(loaded!=Rule(item))throw new InvalidOperationException("This game changed elsewhere. Refresh the list before editing.");
        }
        void SaveGame(){
            var item=new GameProfile(id.Text.Trim(),(int)ver.Value);
            item.Validate();
            var old=list.SelectedItem as GameProfile;
            CheckVersion(old);
            if(item!=old&&Rule(item)!=null)throw new ArgumentException("This game and version are already saved. Choose the existing entry.");
            var policy=new GamePolicy(item.Game,item.Version,(int)capacity.Value,(int)rooms.Value,(int)players.Value,hosts.Checked,privacy.Checked,joins.Checked);
            bool rename=old!=null&&item!=old&&loaded!=null;
            if(rename&&!capture&&MessageBox.Show(dlg,$"Move settings to {item}? {old} will return to default settings. Existing rooms keep their original ID and version.","Move game settings",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            Apply(policy.Command());
            if(rename){
                try{Apply(GamePolicy.Delete(old!.Game,old.Version));}
                catch(Exception e){RefreshGames(item);throw new InvalidOperationException("New settings saved. Could not remove the old entry. "+e.Message);}
            }
            RefreshGames(item);
            feedback.Text="Settings saved.";
        }
        void RemoveGame(){
            if(list.SelectedItem is not GameProfile item)return;
            CheckVersion(item);
            if(!capture&&MessageBox.Show(dlg,$"Remove {item} and restore default access and limits? Active rooms will still appear in this list.","Remove game",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            Apply(GamePolicy.Delete(item.Game,item.Version));
            RefreshGames(null);
            feedback.Text="Default settings restored.";
        }
        var saveBtn=Btn("Add game",28,215,172,SaveGame);
        var remove=Btn("Remove",213,215,172,RemoveGame);
        void RefreshGames(GameProfile? selection){
            list.Items.Clear();list.Items.Add("+ Add another game");
            var saved=stats.GamePolicies.Select(r=>new GameProfile(r.Game,r.Version));
            var live=stats.Rooms.Select(r=>new GameProfile(r.Game,r.Version));
            list.Items.AddRange(saved.Concat(live).Distinct().OrderBy(x=>x.Game).ThenBy(x=>x.Version).ToArray());
            list.SelectedIndex=selection==null?0:Math.Max(0,list.Items.IndexOf(selection));
        }
        list.SelectedIndexChanged+=(_,_)=>{
            var item=list.SelectedItem as GameProfile;
            id.Text=item?.Game??"";ver.Value=item?.Version??1;
            loaded=Rule(item);
            var policy=loaded??new GamePolicy("default",1);
            capacity.Value=policy.Capacity;rooms.Value=policy.MaxRooms;players.Value=policy.MaxPlayers;
            hosts.Checked=policy.Hosting;privacy.Checked=policy.AllowPrivate;joins.Checked=policy.AllowJoins;
            saveBtn.Text=loaded==null?"Add game":"Save changes";remove.Enabled=loaded!=null;
            feedback.Text=item==null?"":loaded==null?"Live game • using defaults":"Saved game";
        };
        Btn("Refresh list",28,318,120,()=>RefreshGames(list.SelectedItem as GameProfile));
        TextAt("Use lowercase letters, digits, _ or - in game IDs.",159,315,230,52);
        var first=stats.GamePolicies.FirstOrDefault();
        RefreshGames(first==null?null:new GameProfile(first.Game,first.Version));
        Btn("Export 3DS integration ZIP",28,265,357,()=>{
            var item=new GameProfile(id.Text.Trim(),(int)ver.Value);item.Validate();
            using var save=new SaveFileDialog{FileName=$"{item.Game}-v{item.Version}-SDK.zip",Filter="ZIP archive|*.zip"};
            if(save.ShowDialog(dlg)==DialogResult.OK){
                ExportKit(save.FileName,item.Game,item.Version);
                MessageBox.Show(dlg,"Extract the ZIP and open START-HERE.md for setup and testing.","Kit ready");
            }
        });

        Btn("Check LAN",28,373,120,()=>MessageBox.Show(dlg,LanCheck.Report(cfg),"Local network check"));
        Btn("Setup and integration guide",158,373,227,()=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe"){Arguments="\""+Path.Combine(AppContext.BaseDirectory,"START-HERE.txt")+"\"",UseShellExecute=true}));
        Title("Pair a phone",688,12);
        using var gen=new QRCodeGenerator();using var data=gen.CreateQrCode(uri,QRCodeGenerator.ECCLevel.M);
        using var code=new PngByteQRCode(data);using var stream=new MemoryStream(code.GetGraphic(6));
        using var image=Image.FromStream(stream);
        Add(new PictureBox{Image=image,SizeMode=PictureBoxSizeMode.Zoom},691,66,260,260);
        Btn("Copy link",691,335,116,()=>Clipboard.SetText(uri));
        Btn("Find APK",821,335,130,()=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe"){Arguments="/select,\""+Path.Combine(AppContext.BaseDirectory,"RelayHub.apk")+"\"",UseShellExecute=true}));
        TextAt("Scan with your phone, verify the server, then sign in. Set your login in Settings.",691,383,305,55);
        var status=Add(new Label{Text=CertificateStatus.Describe(),ForeColor=Mint},28,416,360,28);
        Btn("Renew TLS certificate now",28,450,357,()=>{
            if(server==null)throw new InvalidOperationException("Start hosting first.");
            server.RenewNow();status.Text=CertificateStatus.Describe();
        });
        TextAt("SHA-256 key fingerprint",691,441,312,23);
        Add(new Label{Text=pin[..32]+"\n"+pin[32..],Font=new Font("Consolas",10),ForeColor=Mint},691,465,326,50);
        #if DEBUG
        if(capture){
            dlg.ShowInTaskbar=false;dlg.Opacity=0;
            dlg.Shown+=(_,_)=>{
                if(external||background)throw new InvalidOperationException("Manager checks require an isolated local dashboard.");
                list.SelectedIndex=0;
                id.Text="sky_racers";ver.Value=2;
                capacity.Value=4;rooms.Value=3;players.Value=9;
                hosts.Checked=privacy.Checked=joins.Checked=false;
                SaveGame();
                var sample=new GameProfile("sky_racers",2);
                list.SelectedIndex=0;
                if(capacity.Value!=8||rooms.Value!=0||players.Value!=0||!hosts.Checked||!privacy.Checked||!joins.Checked)throw new Exception("Default limits were not restored.");
                list.SelectedItem=sample;
                if(loaded!=new GamePolicy("sky_racers",2,4,3,9,false,false,false)||capacity.Value!=4||rooms.Value!=3||players.Value!=9||hosts.Checked||privacy.Checked||joins.Checked)throw new Exception("Saved controls did not reload.");
                ver.Value=3;hosts.Checked=joins.Checked=true;
                SaveGame();
                if(Rule(sample)!=null||loaded!=new GamePolicy("sky_racers",3,4,3,9,true,false,true))throw new Exception("Game migration failed.");

                foreach(var field in new[]{capacity,rooms,players}){
                    var caption=dlg.Controls.OfType<Label>().Single(l=>l.Text==field.AccessibleName);
                    if(caption.Right+8>field.Left||dlg.Controls.Cast<Control>().Any(other=>other!=field&&other.Bounds.IntersectsWith(field.Bounds)))
                        throw new Exception("Overlapping Game Manager control: "+field.AccessibleName);
                }
                rooms.Value=players.Value=65535;
                using var full=new Bitmap(dlg.Width,dlg.Height);
                dlg.DrawToBitmap(full,new Rectangle(Point.Empty,dlg.Size));
                full.Save(Path.Combine(AppContext.BaseDirectory,"manager.png"));
                RemoveGame();
                if(stats.GamePolicies.Any(r=>r.Game=="sky_racers"))throw new Exception("Remove game failed.");
                Console.WriteLine("PASS manager controls, defaults, six policy settings, rename and removal");
                dlg.Close();
            };
        }
#endif
        dlg.ShowDialog(this);
    }
    internal static void ExportKit(string target,string game,int version){
        if(!Regex.IsMatch(game,@"\A[a-z0-9_-]{1,32}\z")||version<1)throw new ArgumentException("Invalid game ID or version.");
        string folder=Path.Combine(AppContext.BaseDirectory,"SDK");
        var cfg=Hub.Settings;
        var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Create)){
                void Write(string name,string content){using var file=new StreamWriter(zip.CreateEntry(name).Open());file.Write(content);}
                string[] files=["AI-HANDOFF.md","CMakeLists.txt","Direct-v1.md","Makefile","START-HERE.md","include/relayhub_config.h","include/relayhub_v1.h","include/relayhub.h","sample/main.c","sample/motion.h","source/https.c","source/relayhub.c","tests/local.c","tests/unit.c"];
                foreach(string file in files.Select(name=>Path.Combine(folder,name))){
                    var path=Path.GetRelativePath(folder,file).Replace('\\','/');
                    if(path is "include/relayhub_config.h" or "relayhub.pem" or "romfs/relayhub.pem")continue;
                    zip.CreateEntryFromFile(file,path);
                }
                Write("include/relayhub_config.h",$"#pragma once\n#define RH_SERVER_URL \"https://{cfg.Host}:{cfg.Listen}\"\n#define RH_SERVER_PIN \"sha256//{Hub.Pin}\"\n#ifdef __3DS__\n#define RH_CA_FILE \"romfs:/relayhub.pem\"\n#else\n#define RH_CA_FILE \"relayhub.pem\"\n#endif\n#define RH_GAME \"{game}\"\n#define RH_VERSION {version}\n");
                foreach(string name in new[]{"relayhub.pem","romfs/relayhub.pem"})zip.CreateEntryFromFile(Path.Combine(Hub.Home,"root.pem"),name);
                Write("SERVER.txt",$"Game {game} v{version}\nPublic https://{cfg.Host}:{cfg.Listen}\nLAN https://{cfg.Lan}:{cfg.Listen}\n");
            }
            File.Move(temp,target,true);
        }finally{File.Delete(temp);}
    }
}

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
        using var dlg=new Form{Text="RelayHub  /  Game Manager",StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(760,520),BackColor=Background,ForeColor=White,Font=new Font("Segoe UI",10),AutoScaleMode=AutoScaleMode.Dpi,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog};
        T Add<T>(T control,int x,int y,int w,int h)where T:Control{control.SetBounds(x,y,w,h);dlg.Controls.Add(control);return control;}
        void Title(string t,int x,int y)=>Add(new Label{Text=t,Font=new Font("Segoe UI",16,FontStyle.Bold),ForeColor=Mint},x,y,380,40);
        void TextAt(string t,int x,int y,int width,int h=35)=>Add(new Label{Text=t},x,y,width,h);
        Button Btn(string s,int x,int y,int w,Action action){
            var btn=Add(new Button{Text=s,BackColor=PanelBg,FlatStyle=FlatStyle.Flat},x,y,w,38);
            btn.Click+=(_,_)=>{try{action();}catch(Exception ex){MessageBox.Show(dlg,ex.Message,"RelayHub");}};return btn;
        }
        Title("Link a game",26,20);
        TextAt($"HTTPS    {cfg.Host}:{cfg.Listen}\nLocal      {cfg.Lan}:{cfg.Listen}",28,72,385,57);
        TextAt("Game ID",28,142,240);
        var id=Add(new TextBox{Text="mygame",MaxLength=32},28,171,232,32);
        TextAt("Version",278,142,96);
        var ver=Add(new NumericUpDown{Minimum=1,Maximum=65535},278,171,105,32);
        TextAt("Use lowercase letters, digits, _ or -. Each game ID and protocol version gets its own room list.",28,209,370,65);
        Btn("Export 3DS integration ZIP",28,278,357,()=>{
            using var save=new SaveFileDialog{FileName="RelayHub-SDK.zip",Filter="ZIP archive|*.zip"};
            if(save.ShowDialog(dlg)==DialogResult.OK){
                ExportKit(save.FileName,id.Text,(int)ver.Value);
                MessageBox.Show(dlg,"Extract the ZIP and open START-HERE.md for setup and testing.","Kit ready");
            }
        });
        TextAt("The ZIP includes your server settings, public certificate, sample game and START-HERE.md.",28,325,370,50);
        Btn("Open setup and integration guide",28,373,357,()=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe"){Arguments="\""+Path.Combine(AppContext.BaseDirectory,"START-HERE.txt")+"\"",UseShellExecute=true}));
        Title("Pair a phone",422,20);
        using var gen=new QRCodeGenerator();using var data=gen.CreateQrCode(uri,QRCodeGenerator.ECCLevel.M);
        using var code=new PngByteQRCode(data);using var stream=new MemoryStream(code.GetGraphic(6));
        using var image=Image.FromStream(stream);
        Add(new PictureBox{Image=image,SizeMode=PictureBoxSizeMode.Zoom},425,66,260,260);
        Btn("Copy link",425,335,116,()=>Clipboard.SetText(uri));
        Btn("Find APK",555,335,130,()=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe"){Arguments="/select,\""+Path.Combine(AppContext.BaseDirectory,"RelayHub.apk")+"\"",UseShellExecute=true}));
        TextAt("Scan with your phone, verify the server, then sign in. Set your login in Settings.",425,383,305,55);
        var status=Add(new Label{Text=CertificateStatus.Describe(),ForeColor=Mint},28,416,360,28);
        Btn("Renew TLS certificate now",28,450,357,()=>{
            if(server==null)throw new InvalidOperationException("Start hosting first.");
            server.RenewNow();status.Text=CertificateStatus.Describe();
        });
        TextAt("SHA-256 key fingerprint",425,441,312,23);
        Add(new Label{Text=pin[..32]+"\n"+pin[32..],Font=new Font("Consolas",10),ForeColor=Mint},425,465,326,50);
        #if DEBUG
        if(capture){
            dlg.ShowInTaskbar=false;dlg.Opacity=0;
            dlg.Shown+=(_,_)=>{
                using var full=new Bitmap(dlg.Width,dlg.Height);
                dlg.DrawToBitmap(full,new Rectangle(Point.Empty,dlg.Size));
                full.Save(Path.Combine(AppContext.BaseDirectory,"manager.png"));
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

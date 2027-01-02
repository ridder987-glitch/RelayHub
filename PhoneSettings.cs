internal sealed partial class Dashboard
{
    readonly ActionButton passwordButton=new(){Primary=true},revoke=new(){Text="Revoke access",Accent=Pink},
        allowPhone=new(),disablePhones=new(){Text="Disable phone access",Accent=Pink};
    readonly ActionButton phoneList=new();
    readonly TextBox loginName=LoginField("Username",false),loginPassword=LoginField("Password",true),
        loginConfirm=LoginField("Confirm password",true);
    bool showPhones,editingAccount;
    string? loginMessage;
    Color loginColor=Grey;
    bool LoginPage=>view==6&&!showPhones;
    static TextBox LoginField(string label,bool secret)=>new(){
        AccessibleName=label,UseSystemPasswordChar=secret,MaxLength=secret?128:32,
        BackColor=C(0x0B111B),ForeColor=White,AutoSize=false,BorderStyle=BorderStyle.FixedSingle};
    void ClearSecret(){loginPassword.Clear();loginConfirm.Clear();}
    void ArrangeLogin(){
        int edge=W-380;
        int D(int n)=>(int)Math.Round(n*ScaleFactor);
        void Field(TextBox box,int x,int y,int w){
            box.Font=F(D(17));box.SetBounds(D(x),D(y+BannerHeight),D(w),D(34));
        }
        int half=(edge-90)/2;
        Field(loginName,52,314,edge-74);
        Field(loginPassword,52,389,half);
        Field(loginConfirm,68+half,389,half);
    }
    void DrawLogin(TextDraw label,Rule stroke){
        int edge=W-380,half=(edge-90)/2;
        label("Android app login",51,241,18,White,true);
        stroke(31,280,edge-1,280,Line);
        label("Username",51,287,14,White,true);
        label("Letters, numbers, dots, dashes or underscores",146,288,12,Grey,false,edge-158);
        label("Password",51,362,14,White,true);
        label("Confirm password",67+half,362,14,White,true);
        label(loginMessage??(Panel?.Enabled==true?"Leave both password fields blank to keep your current password.":"Use a unique password of 15 to 128 characters."),51,432,14,loginMessage==null?Grey:loginColor,false,edge-66);
        if(H>=653)label("Use these details to sign in to RelayHub on your phone.",51,462,13,Blue,false,edge-66);
    }
    async Task SaveLogin(){
        if(!LoginPage||!passwordButton.Enabled)return;
        var user=loginName.Text.Trim();
        loginColor=Pink;
        if(!PhoneAccess.ValidUsername(user)){
            loginMessage="Use 1–32 letters, numbers, dots, dashes or underscores.";loginName.Focus();Invalidate();return;
        }
        if(loginPassword.Text!=loginConfirm.Text){
            loginMessage="Passwords do not match.";loginConfirm.Focus();Invalidate();return;
        }
        string command="credentials "+user;
        try{
            if(Panel?.Enabled!=true||loginPassword.TextLength>0)command+=" "+PhoneAccess.MakeHash(loginPassword.Text);
        }catch(ArgumentException e){loginMessage=e.Message;loginPassword.Focus();Invalidate();return;}
        ClearSecret();
        loginMessage="Saving…";loginColor=Grey;
        var saved=await ApplyPhoneSetting(command);
        if(saved){loginName.Text=user;loginMessage="Login saved. Use this username and password in RelayHub.";loginColor=Mint;}
        else{loginMessage="Could not finish setup. Check the status message below.";loginColor=Pink;}
        Invalidate();
    }
    PhonePanel? Panel=>background?remote?.Phones:admin?.Phones.Local("list");
    PairedPhone[] Devices=>Panel?.Devices??[];

    void UpdatePhoneSettings(bool allowed){
        var current=Panel;
        bool enabled=current?.Enabled==true;
        bool ready=allowed&&current!=null&&external&&current.Problem==null;
        if(!LoginPage&&editingAccount){
            ClearSecret();loginMessage=null;editingAccount=false;
        }
        if(LoginPage&&!editingAccount&&current!=null){
            editingAccount=true;loginName.Text=current.Username??"";
        }
        phoneList.Visible=allowPhone.Visible=disablePhones.Visible=view==6;
        phoneList.Text=LoginPage?$"Approved phones ({Devices.Length})":"Back to login";
        passwordButton.Visible=loginName.Visible=loginPassword.Visible=loginConfirm.Visible=LoginPage;
        loginName.Enabled=loginPassword.Enabled=loginConfirm.Enabled=ready;
        passwordButton.Text="Save login";
        revoke.Visible=view==6&&showPhones;
        prev.Visible=next.Visible=!LoginPage;
        passwordButton.Enabled=ready;
        revoke.Enabled=ready&&enabled&&selected!=null;
        allowPhone.Enabled=disablePhones.Enabled=ready&&enabled;
        allowPhone.Text=current?.AllowNew==true?"Block new phones":"Allow next phone";
    }
    void PreparePhoneSettings(){
        Controls.AddRange([loginName,loginPassword,loginConfirm,passwordButton,phoneList,revoke,allowPhone,disablePhones]);
        phoneList.Click+=(_,_)=>{showPhones=!showPhones;page=0;selected=null;RefreshStatus();};
        passwordButton.Click+=async(_,_)=>await SaveLogin();
        foreach(var field in new[]{loginName,loginPassword,loginConfirm}){
            field.TextChanged+=(_,_)=>{if(!pending){loginMessage=null;Invalidate();}};
        }
        loginConfirm.KeyDown+=async(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;await SaveLogin();}};
        allowPhone.Click+=async(_,_)=>await ApplyPhoneSetting(Panel?.AllowNew==true?"lock":"allow");
        disablePhones.Click+=async(_,_)=>{
            if(MessageBox.Show(this,"Sign out all phones, remove their access and clear the phone password?",Text,
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                await ApplyPhoneSetting("disable");
        };
        revoke.Click+=async(_,_)=>{
            var phone=Devices.SingleOrDefault(d=>d.Id==selected);
            if(phone!=null&&MessageBox.Show(this,$"Revoke access for {phone.Name}?",Text,
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning)==DialogResult.Yes)await ApplyPhoneSetting("revoke "+phone.Id);
        };
    }
#if DEBUG
    internal void CheckSettingsNavigation(){
        for(int i=0;i<tabs.Length;i++){
            tabs[i].PerformClick();
            if(view!=Routes[i]||!tabs[i].Primary)throw new Exception("Tab routing failed");
        }
        void CheckLogin(){
            if(!LoginPage||!loginName.Visible||!loginPassword.Visible||!loginConfirm.Visible||
                !passwordButton.Visible||!loginPassword.UseSystemPasswordChar||!loginConfirm.UseSystemPasswordChar||
                external&&!passwordButton.Enabled)throw new Exception("Missing login controls");
        }
        CheckLogin();
        phoneList.PerformClick();
        if(LoginPage||loginPassword.Visible||!revoke.Visible)throw new Exception("Phone list");
        phoneList.PerformClick();CheckLogin();
        tabs[2].PerformClick();logs.PerformClick();
        if(view!=5||!tabs[2].Primary)throw new Exception("Security log routing");
        tabs[Array.IndexOf(Routes,6)].PerformClick();CheckLogin();
        Console.WriteLine("PASS actual Settings tab button, username, masked password fields, approved phones and security log");
    }
#endif
    async Task<bool> ApplyPhoneSetting(string action){
        if(pending||closing)return false;
        pending=true;RefreshStatus();
        try{
            if(background){await Request("phones "+action);return remote!=null&&remote.Error==null;}
            if(admin==null||!external)return false;
            var settings=admin.Phones.Local(action);
            if(settings.Problem!=null)throw new InvalidOperationException(settings.Problem);
            if(settings.Enabled&&server==null){
                var instance=new RoomServer(port,true,controls:admin);
                try{await instance.StartAsync(paused:true);}catch{await instance.DisposeAsync();throw;}
                server=instance;network=new NetworkWatch(instance.Record);
                instance.NetworkStatus=()=>network?.Status??"";
                if(!closeRequested)running?.Set();
            }
            if(!settings.Enabled&&server?.Hosting==false&&!server.Lockdown){
                running?.Reset();network?.Dispose();network=null;
                var old=server;server=null;await old.DisposeAsync();
            }
            note="Phone settings saved.";noteColor=Grey;return true;
        }catch(Exception ex){note=ex.Message;noteColor=Pink;return false;}
        finally{pending=false;RefreshStatus();if(closeRequested)BeginInvoke(Close);}
    }
}


internal sealed partial class Dashboard
{
    readonly ActionButton protect=new(){Text="Attack protection",Accent=Mint};
    string LockdownTitle=>stats.Admin?.Protection.Automatic==true?"Automatic lockdown":"Emergency lockdown";
    string LockdownDetail=>stats.Admin?.Protection is {Automatic:true,RecoverAt:>0} p
        ?$"Recovery scheduled for {LocalTime(p.RecoverAt)}. Restore can reopen sooner."
        :"New games are blocked until you choose Restore.";
    static string LocalTime(long ms)=>ms is >=0 and <=253402300799999L
        ?DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"):"Unknown";

    void ShowProtection(bool check=false){
        if(!protect.Enabled||stats.Admin?.Protection is not {} original||closing)return;
        var screen=Screen.FromControl(this).WorkingArea;
        float scale=Math.Min(DpiScale,Math.Min((screen.Width-40)/820f,(screen.Height-80)/570f));
        int D(int n)=>(int)Math.Round(n*scale);
        using var dialog=new Form{
            Text="Attack protection",StartPosition=FormStartPosition.CenterParent,AutoScaleMode=AutoScaleMode.None,
            ShowInTaskbar=false,MinimizeBox=false,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog,
            ClientSize=new Size(D(820),D(570)),BackColor=Background,ForeColor=White,Icon=Icon};
        T Put<T>(T c,int x,int y,int width,int height,int size=14,bool bold=false) where T:Control {
            c.SetBounds(D(x),D(y),D(width),D(height));c.Font=F(D(size),bold);dialog.Controls.Add(c);return c;
        }
        Label Caption(string t,int x,int y,int width,int h,Color color,int size=14,bool bold=false)
            =>Put(new Label{Text=t,ForeColor=color,UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft},x,y,width,h,size,bold);
        ComboBox Choices(string name,int x,int w,string[] labels,int index){
            Caption(name,x,83,w,22,Grey,13,true);
            var list=Put(new ComboBox{AccessibleName=name,DropDownStyle=ComboBoxStyle.DropDownList,
                FlatStyle=FlatStyle.Flat,BackColor=PanelBg,ForeColor=White},x,109,w,30,15);
            list.Items.AddRange(labels);
            list.SelectedIndex=index;
            return list;
        }
        var status=Caption("",24,13,772,29,White,19,true);
        var detail=Caption("",24,43,772,26,Grey);
        var enabled=Put(new CheckBox{Text="Automatic lockdown",Checked=original.Enabled,ForeColor=White,
            FlatStyle=FlatStyle.Standard},24,101,236,40,16,true);
        string[] sensitivities=["low","normal","high"];
        int[] delays=[0,5,15,30];
        var sensitivity=Choices("Sensitivity",285,227,["Low","Normal","High"],Array.IndexOf(sensitivities,original.Sensitivity));
        var recovery=Choices("Recovery after automatic lockdown",540,256,
            ["Manual restore","After 5 minutes","After 15 minutes","After 30 minutes"],Array.IndexOf(delays,original.Recovery));
        var help=Caption("",24,146,772,47,Grey);
        void Guidance(){
            sensitivity.Enabled=true;
            recovery.Enabled=enabled.Checked;
            help.Text=!enabled.Checked?"Rate limits, temporary bans and alerts stay on. Saving cancels scheduled recovery. Use Restore to end any active lockdown.":
                "Medium threats can trigger a 10-minute IP ban. Critical threats can lock down multiplayer. "+
                (recovery.SelectedIndex==0?"Use Restore to reopen.":"Continued traffic may delay recovery. Manual lockdowns always require Restore.");
        }
        enabled.CheckedChanged+=(_,_)=>Guidance();
        recovery.SelectedIndexChanged+=(_,_)=>Guidance();
        Guidance();
        Caption("Attack history",24,205,173,28,White,18,true);
        var totals=Caption("",200,205,596,28,Blue,14,true);
        totals.TextAlign=ContentAlignment.MiddleRight;
        var table=Put(new DataGridView{AccessibleName="Recent protection events",ReadOnly=true,AllowUserToAddRows=false,
            AllowUserToDeleteRows=false,AllowUserToResizeRows=false,AllowUserToResizeColumns=false,MultiSelect=false,
            RowHeadersVisible=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,BorderStyle=BorderStyle.None,
            BackgroundColor=PanelBg,GridColor=Line,CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None,EnableHeadersVisualStyles=false,
            AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.AllCells,ColumnHeadersHeight=D(32),
            ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing},24,241,772,254,13);
        table.DefaultCellStyle=new DataGridViewCellStyle{BackColor=PanelBg,ForeColor=White,SelectionBackColor=C(0x294762),
            SelectionForeColor=White,Padding=new Padding(D(4),D(5),D(4),D(5)),WrapMode=DataGridViewTriState.True};
        table.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle{BackColor=Line,ForeColor=White,Font=F(D(13),true),
            Padding=new Padding(D(4),0,0,0)};
        void Column(string title,int width){
            table.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=title,Width=D(width),SortMode=DataGridViewColumnSortMode.NotSortable});
        }
        Column("Local time",159);Column("Level",85);Column("Count",68);Column("Sources",76);Column("Event",302);
        table.Columns[4].AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;
        var empty=Caption("No protection events recorded yet.",40,338,723,35,Grey);
        empty.BackColor=PanelBg;empty.TextAlign=ContentAlignment.MiddleCenter;empty.BringToFront();
        var message=Caption("",24,501,482,58,Pink,13);
        var cancel=Put(new ActionButton{Text="Close",DialogResult=DialogResult.Cancel},520,512,114,38,14,true);
        var save=Put(new ActionButton{Text="Save settings",Primary=true},645,512,151,38,14,true);
        dialog.CancelButton=cancel;
        bool saving=false;
        AttackEntry[]? displayed=null;
        void UpdateDialog(){
            if(saving)return;
            var current=stats.Admin?.Protection;
            bool ready=current!=null&&(!background||connected);
            bool stale=ready&&(current!.Enabled!=original.Enabled||current.Sensitivity!=original.Sensitivity||current.Recovery!=original.Recovery);
            save.Enabled=ready&&!stale&&!pending&&!testing&&!closing;
            status.Text=!ready?"Waiting for server":IsLocked?LockdownTitle:IsRunning?"Hosting active":"Hosting stopped";
            status.ForeColor=!ready?Grey:IsLocked?Pink:Mint;
            detail.Text=!ready?"History may be out of date. Reconnecting…":IsLocked?LockdownDetail:
                "High sensitivity responds sooner. Manual lockdown always requires Restore, even after restart.";
            if(stale)message.Text="Settings changed elsewhere. Close and reopen this window.";
            if(current==null)return;
            totals.Text=$"Low   {current.Low:N0}         Medium   {current.Medium:N0}         Critical   {current.Critical:N0}";
            if(displayed!=null&&displayed.SequenceEqual(current.History))return;
            displayed=current.History;
            table.Rows.Clear();
            empty.Visible=displayed.Length==0;
            foreach(var item in displayed){
                int row=table.Rows.Add(LocalTime(item.At),item.Level,item.Count==0?"—":item.Count.ToString("N0"),
                    item.Sources==0?"—":item.Sources.ToString("N0"),item.Message);
                table.Rows[row].Cells[1].Style.ForeColor=item.Level switch{
                    "Critical"=>Pink,"Medium"=>C(0xFFCF85),"Recovery"=>Mint,_=>Blue};
            }
            table.ClearSelection();
        }
        using var refresh=new System.Windows.Forms.Timer{Interval=750};
        refresh.Tick+=(_,_)=>UpdateDialog();
        dialog.FormClosing+=(_,e)=>{if(saving&&e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
        save.Click+=async(_,_)=>{
            UpdateDialog();
            if(!save.Enabled||saving)return;
            string command=$"protection {(enabled.Checked?1:0)} {sensitivities[sensitivity.SelectedIndex]} {delays[recovery.SelectedIndex]}";
            saving=pending=true;
            save.Enabled=cancel.Enabled=enabled.Enabled=sensitivity.Enabled=recovery.Enabled=false;
            message.Text="Saving…";
            RefreshStatus();
            bool success=false;
            try{
                if(background){
                    await Request(command);
                    if(!connected||remote==null)throw new InvalidOperationException("Server unavailable. Check the connection and try again.");
                    if(remote.Error!=null)throw new InvalidOperationException(remote.Error);
                }else if(admin!=null)admin.Execute(command,server);
                else throw new InvalidOperationException("Administration unavailable.");
                success=true;
            }catch(Exception e){message.Text=e.Message;}
            finally{
                saving=pending=false;
                if(!IsDisposed)RefreshStatus();
                if(closeRequested&&!IsDisposed)BeginInvoke(Close);
            }
            if(dialog.IsDisposed)return;
            if(success)dialog.DialogResult=DialogResult.OK;
            else{cancel.Enabled=enabled.Enabled=true;Guidance();UpdateDialog();}
        };
        UpdateDialog();
        refresh.Start();
#if DEBUG
        if(check){
            if(external||background)throw new InvalidOperationException("Local tests only");
            dialog.Opacity=0;
            dialog.Shown+=(_,_)=>{
                try{
                    using var bitmap=new Bitmap(dialog.Width,dialog.Height);
                    dialog.DrawToBitmap(bitmap,new Rectangle(Point.Empty,dialog.Size));
                    bitmap.Save(Path.Combine(AppContext.BaseDirectory,"protection.png"));
                    if(table.RowCount!=original.History.Length||table.RowCount==0)return;
                    enabled.Checked=false;
                    if(!sensitivity.Enabled||recovery.Enabled)return;
                    enabled.Checked=true;sensitivity.SelectedIndex=2;recovery.SelectedIndex=2;
                    save.PerformClick();
                }finally{if(dialog.DialogResult==DialogResult.None)dialog.DialogResult=DialogResult.Cancel;}
            };
        }
#endif
        dialog.ShowDialog(this);
    }

#if DEBUG
    void CheckProtection(){
        if(external||background||admin==null||!protect.Visible||!protect.Enabled)throw new Exception("Missing protection UI");
        var previous=admin.Protection.Read();
        try{
            ShowProtection(true);
            if(stats.Admin?.Protection is not {Enabled:true,Sensitivity:"high",Recovery:15})
                throw new Exception("Saving protection settings failed");
        }finally{
            admin.Execute($"protection {(previous.Enabled?1:0)} {previous.Sensitivity} {previous.Recovery}",server);
            RefreshStatus();
        }
        Console.WriteLine("PASS desktop protection history and automatic recovery controls");
    }
#endif
}

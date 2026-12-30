using System.Drawing.Drawing2D;
using System.Text;

internal sealed partial class Dashboard
{
    const int HealthPage=7;
    readonly ActionButton[] healthSections=new[]{"Live traffic","Failures","Player history"}
        .Select(t=>new ActionButton{Text=t,AccessibleName=t}).ToArray();
    readonly ActionButton healthReport=new(){Text="Full report",AccessibleName="Read full health report",Accent=Blue};
    HealthView? Health=>stats.Health;
    int HealthCount=>period switch{
        1=>Health?.Failures.Length??0,2=>Health?.Connections.Length??0,_=>0};
    string HealthFooter=>period switch{
        1=>"Failure counts cover the last 15 minutes. Percentages show each cause’s share of all failures.",
        2=>"Up to 60 recent entries from the last 7 days, newest first. An IP can represent several players on one network.",
        _=>"Traffic shows gameplay data passing through the relay. Direct connections are outside these measurements."};

    void PrepareHealth(){
        foreach(var b in healthSections)b.Click+=(_,_)=>SwitchView(HealthPage,Array.IndexOf(healthSections,b));
        healthReport.Click+=(_,_)=>ShowHealthReport();
        Controls.AddRange([..healthSections,healthReport]);
    }

    void LayoutHealth(Action<Button,int,int,int,int,int> set){
        int step=Math.Min(162,(W-436)/3);
        for(int i=0;i<healthSections.Length;i++)set(healthSections[i],44+i*step,241,step-8,33,13);
        set(healthReport,W-344,H-128,298,34,14);
    }

    void UpdateHealth(){
        bool active=view==HealthPage;
        foreach(var b in healthSections)b.Visible=active;
        healthReport.Visible=active;
        if(!active)return;
        prev.Visible=next.Visible=period!=0;
        for(int i=0;i<healthSections.Length;i++){
            healthSections[i].Primary=i==period;
            healthSections[i].Invalidate();
        }
        healthReport.AccessibleDescription=Health is { } data
            ? $"{Score(data)}. {data.Summary} {data.Alerts.Length} alerts. Open the report for all values and event details."
            : "Waiting for the server health report.";
    }

    static string Score(HealthView? data)=>data?.Score switch{
        null=>"No data",<0=>"Paused",var value=>$"{value} / 100"};
    static string CpuText(HealthView? data)=>data is {Cpu:>=0}?$"{data.Cpu:0.0}%":"—";
    static string MemoryText(HealthView? data)=>data is {Memory:>0}?Volume(data.Memory):"—";
    static string Rate(long bytes)=>Volume(bytes)+"/s";
    static DateTimeOffset LocalStamp(long value)=>DateTimeOffset.FromUnixTimeMilliseconds(value).ToLocalTime();

    void DrawHealth(Graphics g,TextDraw label,Rule rule,PointDraw dot){
        var data=Health;
        int edge=W-380,span=(W-45)/4;
        var gold=C(0xFFCB70);
        Color grade=data?.Score switch{null or <0=>Grey,>=85=>Mint,>=60=>gold,_=>Pink};
        void Metric(int i,string title,string value,Color color){
            int x=30+span*i;
            Box(g,x,141,span-15,74,10,PanelBg,Line);int pad=15;
            label(title,x+pad,146,14,Grey,true,span-pad-22);
            label(value,x+pad,169,value.Length>10?20:27,color,true,span-pad-(i==0?70:22));
        }
        Metric(0,"Health score",Score(data),grade);
        Metric(1,"Server CPU",CpuText(data),White);
        Metric(2,"Server RAM",MemoryText(data),White);
        Metric(3,"Alerts",data?.Alerts.Length.ToString()??"—",data?.Alerts.Length>0?gold:White);
        using(var rim=new Pen(Line,5))g.DrawEllipse(rim,span-46,160,36,36);
        if(data is { Score:>0 }){
            using var arc=new Pen(grade,5){StartCap=LineCap.Round,EndCap=LineCap.Round};
            g.DrawArc(arc,span-46,160,36,36,-90,360*data.Score/100f);
        }
        Box(g,30,231,edge-30,H-310,11,PanelBg,Trim);
        rule(31,284,edge-1,284,Line);
        if(period==0){
            DrawRelayChart(g,label,rule,dot,edge,data);
        }else{
            DrawHealthTable(g,label,rule,edge,data);
        }

        int right=W-360,left=right+16;
        Box(g,right,231,330,H-310,11,PanelBg,Trim);
        label("Health check",left,241,18,White,true);
        rule(right+1,284,W-31,284,Line);
        string summary=data?.Summary.Replace(" −","\u00A0−")??(background&&!connected?"Waiting for the Windows boot task.":"Start hosting to see live diagnostics.");
        int maxLines=H<690?3:4;
        int textHeight=HealthText(g,summary,left,298,298,maxLines,14,grade);
        int y=298+Math.Max(textHeight,26)+14;
        rule(left,y,left+298,y,Line);
        label("Alerts",left,y+8,16,White,true);
        y+=42;
        string[] alerts=data?.Alerts??[];
        if(alerts.Length==0){
            dot(left+5,y+13,4,data is {Score:>=0}?Mint:Grey);
            label(data is {Score:>=0}?"No alerts reported":"No alerts available",left+17,y,14,Grey);
            if(H-140-y>112){
                HealthText(g,"Alerts flag high ping (150 ms or more), sharp spikes and repeated disconnects on the same network.",left,y+37,298,4,13,Grey);
            }
        }else{
            int shown=0;
            foreach(var alert in alerts){
                int room=H-140-y-(shown+1<alerts.Length?25:0);
                if(room<36)break;
                dot(left+5,y+10,4,gold);
                y+=HealthText(g,alert,left+17,y,281,Math.Min(3,room/18),13,White)+10;
                shown++;
            }
            if(shown<alerts.Length)label($"+{alerts.Length-shown} more in full report",left,H-162,12,Blue,true);
        }
    }

    int HealthText(Graphics g,string text,int x,int y,int width,int lines,int size,Color color){
        using var brush=new SolidBrush(color);
        using var format=new StringFormat{Trimming=StringTrimming.EllipsisWord,FormatFlags=StringFormatFlags.LineLimit};
        var font=F(size);
        int max=(int)Math.Ceiling(font.GetHeight(g)*lines)+1;
        var bounds=new RectangleF(x,y,width,max);
        g.DrawString(text,font,brush,bounds,format);
        return Math.Min(max,(int)Math.Ceiling(g.MeasureString(text,font,width,format).Height));
    }

    void Plot(Graphics g,TextDraw label,Rule rule,PointDraw dot,int x,int y,int width,int height,
              string title,long[]? rates,Color color){
        dot(x+5,y+13,4,color);
        label(title,x+16,y,15,White,true);
        bool sampled=rates is {Length:>0} && Health is {Score:>=0};
        long peak=sampled?rates!.Max():0;
        label(sampled?Rate(rates![^1]):"—",x+118,y,15,color,true,width/2);
        if(sampled)label("Peak   "+Rate(peak),x+width-166,y+1,13,Grey,false,166);
        int top=y+34,bottom=y+height-11;
        if(bottom<=top)return;
        for(int i=0;i<=2;i++){
            if(!sampled&&i==1)continue;
            int line=top+(bottom-top)*i/2;
            rule(x,line,x+width,line,Line);
        }
        if(!sampled){
            label(Health?.Score switch{null=>"Data unavailable",<0=>"Hosting paused",_=>"Waiting for a sample"},
                x,(top+bottom)/2-12,14,Grey,false,width,true);
            return;
        }
        int count=Math.Min(60,rates!.Length);
        long scale=Math.Max(1,peak);
        var points=new PointF[count];
        for(int i=0;i<count;i++){
            float value=Math.Clamp((float)rates[rates.Length-count+i]/scale,0,1);
            points[i]=new PointF(x+width*(60-count+i)/59f,bottom-value*(bottom-top));
        }
        if(count>1){
            using var fill=new LinearGradientBrush(new Point(x,top),new Point(x,bottom),
                Color.FromArgb(58,color),Color.FromArgb(3,color));
            PointF[] area=[new(points[0].X,bottom),..points,new(points[^1].X,bottom)];
            g.FillPolygon(fill,area);
            using var pen=new Pen(color,2){LineJoin=LineJoin.Round};
            g.DrawLines(pen,points);
        }
        dot(x+width,(int)Math.Round(points[^1].Y),3,color);
    }

    void DrawHealthTable(Graphics g,TextDraw label,Rule rule,int edge,HealthView? data){
        bool failure=period==1;
        int[] col=failure?[48,edge-280,edge-151,edge-77,edge-10]:[48,127,Math.Max(255,(int)(edge*.46)),edge-155,edge-74,edge-8];
        string[] headers=failure?["CAUSE","SHARE","COUNT","PERCENT"]:["LOCAL TIME","ROOM / IP","ROLE / EVENT","ELAPSED","PING"];
        for(int i=0;i<headers.Length;i++)label(headers[i],col[i],285,11,Grey,true,col[i+1]-col[i]-4);
        rule(31,307,edge-1,307,Line);
        if(HealthCount==0){
            int mid=(H+165)/2;
            label(failure?"No recent failures":"No player history",31,mid-27,17,White,true,edge-32,true);
            label(failure?"Failed connections from the past 15 minutes appear here.":
                "Connection records appear here as players use the server.",31,mid+2,14,Grey,false,edge-32,true);
        }
        long total=data?.Failures.Sum(f=>(long)f.Count)??0;
        for(int j=0;j<Rows && page*Rows+j<HealthCount;j++){
            int i=page*Rows+j,y=309+j*41;
            void Cell(int n,string s,Color c,int dy=8,int size=13,bool bold=false)=>
                label(s,col[n],y+dy,size,c,bold,col[n+1]-col[n]-6);
            if(failure){
                var row=data!.Failures[i];
                Cell(0,row.Cause,White,bold:true);
                using var track=new SolidBrush(Line);
                using var fill=new SolidBrush(Blue);
                g.FillRectangle(track,col[1],y+17,107,7);
                if(row.Count>0&&total>0)g.FillRectangle(fill,col[1],y+17,(float)Math.Max(2,row.Count*107d/total),7);
                Cell(2,row.Count.ToString("N0"),White,bold:true);
                Cell(3,Percentage(row.Count,total),Blue,bold:true);
            }else{
                var row=data!.Connections[i];
                var at=LocalStamp(row.At);
                Cell(0,at.ToString("HH:mm:ss"),White,0,13,true);
                Cell(0,at.ToString("MMM d"),Grey,17,12);
                Cell(1,row.Room,White,0,col[2]-col[1]<160?12:13,true);
                Cell(1,row.Ip,Grey,17,12);
                Cell(2,row.Role,Grey,0,12);
                Cell(2,row.Event,Blue,16,col[3]-col[2]<180?12:13,true);
                Cell(3,Duration(row.Seconds),White);
                Cell(4,Latency(row.Ping),Quality(row.Ping).Color,bold:true);
            }
            rule(45,y+40,edge-14,y+40,Line);
        }
        rule(31,H-142,edge-1,H-142,Line);
        label($"Page {page+1} of {PageCount}   ·   "+(failure?$"{total:N0} failures in 15 min":$"{HealthCount} recent entries"),47,H-123,13,Grey);
    }

    string HealthTextReport(){
        var data=Health;
        if(data==null)return "No health information is available yet.";
        var text=new StringBuilder();
        text.AppendLine($"Server health   ·   {DateTime.Now:g}").AppendLine();
        text.AppendLine($"Score   {Score(data)}   ·   {data.Summary}");
        text.AppendLine($"Server CPU   {CpuText(data)}      RAM   {MemoryText(data)}");
        void Stream(string name,long[] rates){
            if(data.Score<0||rates.Length==0){text.AppendLine($"{name}   —");return;}
            text.AppendLine($"{name}   {Rate(rates[^1])}   ·   Peak {Rate(rates.Max())} over the last {rates.Length} samples");
        }
        Stream("Upload",data.Upload);
        Stream("Download",data.Download);
        text.AppendLine().AppendLine($"Alerts   ·   {data.Alerts.Length}");
        text.AppendLine("High ping starts at 150 ms. Spikes indicate a sharp rise above a connection’s usual ping.");
        text.AppendLine("Three or more network drops in 15 minutes flag an IP. Several players can share an IP.");
        foreach(var warning in data.Alerts)text.AppendLine(warning);
        text.AppendLine().AppendLine("Failure causes   ·   Last 15 minutes");
        if(data.Failures.Length==0)text.AppendLine("No recent failures.");
        foreach(var row in data.Failures)text.AppendLine($"{row.Cause}   ·   {row.Count:N0}");
        text.AppendLine().AppendLine("Player history   ·   Up to 60 entries from the last 7 days");
        if(data.Connections.Length==0)text.AppendLine("No history yet.");
        foreach(var row in data.Connections){
            text.AppendLine($"{LocalStamp(row.At):MMM d, yyyy  HH:mm:ss}   ·   {row.Room}   ·   {row.Role}   ·   {row.Ip}");
            text.AppendLine($"{row.Event}   ·   {Duration(row.Seconds)} elapsed   ·   Ping {Latency(row.Ping)}").AppendLine();
        }
        return text.ToString();
    }

    void ShowHealthReport(){
        int D(int n)=>(int)Math.Round(n*ScaleFactor);
        using var dialog=new Form{Text="Server health report",StartPosition=FormStartPosition.CenterParent,
            AutoScaleMode=AutoScaleMode.None,ShowInTaskbar=false,BackColor=Background,ForeColor=White,Icon=Icon,
            MinimumSize=new Size(D(440),D(300)),ClientSize=new Size(D(Math.Min(W-30,800)),D(Math.Min(H-50,630))),
            Padding=new Padding(D(15))};
        var report=new TextBox{Text=HealthTextReport(),Multiline=true,ReadOnly=true,WordWrap=true,ScrollBars=ScrollBars.Vertical,
            Font=F(D(15)),BackColor=PanelBg,ForeColor=White,BorderStyle=BorderStyle.FixedSingle,Dock=DockStyle.Fill,
            AccessibleName="Health readings, alerts, failures and connection history",TabIndex=0};
        var done=new ActionButton{Text="Close",Font=F(D(14),true),DialogResult=DialogResult.OK,
            Dock=DockStyle.Bottom,Height=D(39),TabIndex=1};
        dialog.Controls.Add(report);
        dialog.Controls.Add(done);
        dialog.CancelButton=done;
        dialog.Shown+=(_,_)=>{report.Focus();report.Select(0,0);report.ScrollToCaret();};
        dialog.ShowDialog(this);
    }

#if DEBUG
    internal void CheckHealth(){
        int previousView=view,previousSection=period,previousPage=page;
        string? previousKey=selected;
        var size=ClientSize;
        try{
            tabs[Array.IndexOf(Routes,HealthPage)].PerformClick();
            if(view!=HealthPage||!healthReport.Visible||!healthSections.All(b=>b.Visible)||metricSwitch.Visible||
                loginName.Visible||kick.Visible||prev.Visible||next.Visible)throw new Exception("Health navigation failed");
            foreach(var bounds in new[]{MinimumSize,size}){
                ClientSize=bounds;
                for(int i=0;i<healthSections.Length;i++){
                    healthSections[i].PerformClick();
                    if(period!=i||!healthSections[i].Primary||prev.Visible!=(i>0)||next.Visible!=(i>0)||
                       !ClientRectangle.Contains(healthReport.Bounds))throw new Exception("Health section layout failed");
                    using var image=new Bitmap(Width,Height);
                    DrawToBitmap(image,new Rectangle(Point.Empty,Size));
                }
            }
            string report=HealthTextReport();
            if(Health==null||!report.Contains("Score")||!report.Contains("Upload")||
                !report.Contains("Failure causes")||!report.Contains("Player history"))throw new Exception("Health report incomplete");
            Console.WriteLine("PASS Health tab, traffic, failures, player history, full report, minimum window and resize");
        }finally{
            ClientSize=size;SwitchView(previousView,previousSection);page=previousPage;selected=previousKey;RefreshStatus();
        }
    }
#endif
}



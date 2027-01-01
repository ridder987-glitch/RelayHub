internal sealed partial class Dashboard
{
    delegate void TextDraw(string t,int x,int y,int size,Color color,bool bold=false,int width=950,bool center=false);
    delegate void Rule(int x,int y,int x2,int y2,Color c);
    delegate void PointDraw(int x,int y,int r,Color c);
    string Stamp(DateOnly day)=>day.ToString(period switch{0=>"ddd, MMM d",1=>"MMM d, yyyy",_=>"MMMM yyyy"});
    void DrawDirectory(Graphics g,TextDraw label,Rule stroke,PointDraw dot)
    {
        int edge=W-380;
        string[] titles=["","Player directory","IP bans","Traffic & uptime","Server sessions","Security events","Phone access"];
        if(!traffic)titles[3]="Connections";
        string[] headers=view switch{
            1=>["ROOM  /  ROLE","ADDRESS","STATE","PING","AGE"],
            2=>["IP ADDRESS","DURATION","EXPIRES  ·  LOCAL TIME"],
            3 when !traffic=>[period==1?"WEEK OF":"PERIOD","DIRECT","RELAY","PEAK PLAYERS","AVG PING"],
            3=>[period==1?"WEEK OF":"PERIOD","ROOMS","JOINS","RELAYED","UPTIME"],
            4=>["STARTED","LAST ACTIVE","DURATION","STATUS"],
            6=>["APPROVED PHONE","ADDED","KEY ID"],
            _=>["TIME","ADDRESS","EVENT"]};
        int[] xs=view switch{
            1=>[48,edge-407,edge-264,edge-157,edge-85,edge],
            2=>[48,edge-365,edge-218,edge],
            3=>[48,edge-396,edge-315,edge-240,edge-123,edge],
            4=>[48,edge-414,edge-235,edge-119,edge],
            6=>[48,edge-338,edge-135,edge],
            _=>[48,178,318,edge]};
        label(titles[view],47,241,18,White,true);
        for(int i=0;i<headers.Length;i++)label(headers[i],xs[i],279,11,Grey,true,xs[i+1]-xs[i]-5);
        stroke(31,307,edge-1,307,Line);
        if(Count==0){
            int cy=306+(H-450)/2;
            string[] empty=["","No players yet","No active bans","No traffic recorded","No sessions recorded","No events recorded","No approved phones"];
            string[] hint=["","Hosts and guests appear here when they use the server.","Select Ban IP to block an address manually.",
                "Start hosting to record activity.","Uptime history begins when the server starts.","Rejected requests and moderation actions appear here.",
                Panel?.Enabled==true?"Allow a phone, then sign in on Android.":"Choose Back to login to set your username and password."];
            using var pen=new Pen(Blue,2);
            g.DrawEllipse(pen,(edge+30)/2-15,cy-47,30,30);
            dot((edge+30)/2,cy-32,4,Mint);
            bool unavailable=view==6&&(Panel==null||Panel.Problem!=null);
            label(unavailable?"Phone list unavailable":empty[view],31,cy,17,White,true,edge-32,true);
            label(unavailable?"Check the server status below.":hint[view],31,cy+27,14,Grey,false,edge-32,true);
        }
        for(int j=0;j<Rows;j++){
            int index=page*Rows+j,y=309+j*41;
            if(index>=Count)break;
            if(selected!=null&&RowKey(index)==selected)Box(g,35,y,edge-40,40,5,C(0x223D52),Line);
            void Cell(int i,string s,Color color,bool strong=false)=>label(s,xs[i],y+8,13,color,strong,xs[i+1]-xs[i]-6);
            switch(view){
                case 1:
                    var p=Players[index];
                    label(p.Room,xs[0],y-1,14,White,true,xs[1]-xs[0]-8);
                    label(p.Role,xs[0],y+17,11,Grey);
                    Cell(1,p.Ip,Grey);Cell(2,p.State,p.State=="Relaying"?Mint:Blue,true);
                    var grade=Quality(p.Ping);
                    label(Latency(p.Ping),xs[3],y-1,13,White,true,xs[4]-xs[3]-3);
                    dot(xs[3]+4,y+27,3,grade.Color);
                    label(grade.Name,xs[3]+11,y+16,11,grade.Color,true,xs[4]-xs[3]-12);
                    Cell(4,Duration(p.Seconds),Grey);break;
                case 2:
                    var b=Bans[index];
                    Cell(0,b.Ip,White,true);Cell(1,b.Until.HasValue?"Temporary":"Permanent",b.Until.HasValue?Blue:Pink,true);
                    Cell(2,b.Until?.ToLocalTime().ToString("MMM d, yyyy   HH:mm")??"Until removed",Grey);break;
                case 3:
                    var t=Periods[index];Cell(0,Stamp(t.Start),White,true);
                    if(!traffic){
                        Cell(1,t.PeakTracked?t.Direct.ToString("N0"):"—",Blue,true);
                        Cell(2,t.PeakTracked?t.Relays.ToString("N0"):"—",Mint,true);
                        Cell(3,PeakText(t),White,true);Cell(4,Latency(Mean(t)),Quality(Mean(t)).Color,true);break;
                    }
                    Cell(1,t.Rooms.ToString("N0"),Grey);
                    Cell(2,t.Joins.ToString("N0"),Mint,true);Cell(3,Volume(t.Bytes),Grey);Cell(4,Duration(t.UptimeSeconds),White);break;
                case 4:
                    var s=History.Sessions[index];Cell(0,s.Start.ToLocalTime().ToString("MMM d, yyyy  HH:mm"),White,true);
                    Cell(1,s.Status=="Running"?"Now":s.End.ToLocalTime().ToString("MMM d, yyyy  HH:mm"),Grey);
                    Cell(2,Duration(s.UptimeSeconds),Blue);Cell(3,s.Status,s.Status=="Interrupted"?Pink:s.Status=="Running"?Mint:Grey,true);break;
                case 6:
                    var phone=Devices[index];
                    Cell(0,phone.Name,White,true);Cell(1,phone.Added.ToLocalTime().ToString("MMM d, yyyy  HH:mm"),Grey);
                    Cell(2,phone.Key[..10],Blue);break;
                default:
                    var details=Alerts[index].Split("  ",3);
                    for(int i=0;i<details.Length;i++)Cell(i,details[i],i==0?Blue:i==1?Grey:White);break;
            }
            stroke(45,y+40,edge-14,y+40,Line);
        }
    }
    bool DrawAside(Graphics g,TextDraw label,Rule stroke){
        int left=W-360,x=left+16;
        void Title(string text){
            label(text,x,241,18,White,true);
            stroke(left+1,277,W-31,277,Line);
        }
        if(view==0&&stats.Rooms.FirstOrDefault(r=>r.Id==selected) is {} room){
            Title("Room details");
            label(room.Name,x,292,16,White,true,293);
            label($"{room.Game}   /   v{room.Version}",x,321,13,Grey,false,293);
            label($"{room.Status}    {room.Players}/{room.Capacity} players",x,349,14,Blue,true,293);
            if(room.Fields is {Count:>0} fields){
                int y=392;
                foreach(var field in fields){
                    label(field.Key,x,y,14,Grey,false,154);
                    label(field.Value.ToString(),x+158,y,14,Mint,true,135);
                    y+=31;
                }
            }else label("No game details shared",x,393,13,Grey,false,292);
            return true;
        }
        if(view==6){
            Title("Remote administration");
            bool enabled=Panel?.Enabled==true;
            label(enabled?"Login enabled":"Disabled",x,295,19,enabled?Mint:Grey,true);
            label(!enabled?"Save your login to enable phone access.":Panel?.AllowNew==true?
                "The next phone can sign in.":"Only approved phones can sign in.",x,335,14,White,false,297);
            label($"The admin connection uses TCP {port}",x,378,13,Grey);
            label("even while gameplay is paused.",x,398,13,Grey);
            return true;
        }
        if(view is 2 or 5){
            Title(view==2?"Security events":"Protection limits");
            if(view==2){
                int j=0;
                foreach(string entry in Alerts.Take((H-370)/48)){
                    var split=entry.Split("  ",3);
                    if(split.Length<3)continue;
                    int y=285+48*j++;
                    label(split[0]+"    "+split[1],x,y,12,Blue,true);
                    label(split[2],x,y+18,14,White,false,296);
                }
                if(j==0)label("No events yet",x,291,14,Grey);
            }else{
                string[] names=["Requests per second","Requests per minute","Room creations per minute","Joins per minute","Relay opens per minute","Idle relay timeout"];
                string[] limits=["64","240","36","60","60","90 s"];
                label("Per IP address",x,289,13,Blue,true);
                for(int i=0;i<names.Length;i++){
                    label(names[i],x,325+i*38,14,White);
                    label(limits[i],x+242,325+i*38,14,Mint,true);
                }
            }
            return true;
        }
        if(view==1 && CurrentPlayer is PlayerView p){
            Title("Player details");
            string[] fields=["Room", "Role", "IP address", "State", "TCP round trip", "Ping quality", "Data sent", "Time listed"];
            string[] values=[p.Room,p.Role,p.Ip,p.State,Latency(p.Ping),Quality(p.Ping).Name,Volume(p.Bytes),Duration(p.Seconds)];
            for(int i=0;i<fields.Length;i++){
                label(fields[i],x,291+i*33,13,Grey);
                label(values[i],x+111,291+i*33,14,i is 4 or 5?Quality(p.Ping).Color:White,true,186);
            }
            return true;
        }
        if(view==3&&!traffic){
            Title("Connection mix");
            if(Chosen is not HistoryPeriod t)return true;
            label((period==1?"Week of ":"")+Stamp(t.Start),x,286,14,Blue,true);
            if(!t.PeakTracked){
                label("No tracking data for this period.",x,326,14,Grey);
                return true;
            }
            long known=t.Direct+t.Relays;
            int width=known==0?0:(int)Math.Round(296d*t.Direct/known);
            using(var bar=new SolidBrush(known==0?Line:Mint))g.FillRectangle(bar,x,326,296,12);
            if(width>0){using var direct=new SolidBrush(Blue);g.FillRectangle(direct,x,326,width,12);}
            void Metric(string title,string value,int y,Color ink){
                label(title,x,y,14,Grey,false,178);
                label(value,x+178,y,14,ink,true,120);
            }
            Metric("Host-reported direct",Percentage(t.Direct,known),351,Blue);
            Metric("Relay",Percentage(t.Relays,known),383,Mint);
            Metric("Unconfirmed joins",t.Unconfirmed.ToString("N0"),415,White);
            stroke(x,451,x+296,451,Line);
            Metric("Ping samples",t.PingSamples.ToString("N0"),466,White);
            Metric("At or above 150 ms",Percentage(t.SlowSamples,t.PingSamples),498,t.SlowSamples>0?Pink:Grey);
            if(H>690)label("Unconfirmed joins are excluded from the split.",x,547,13,Grey,false,297);
            return true;
        }
        if(view is 3 or 4){
            bool joins=view==3;
            Title(joins?"Guest joins":"Daily uptime");
            var points=(joins?Periods:History.Daily).Reverse().ToArray();
            if(points.Length==0)return true;
            long V(HistoryPeriod p)=>joins?p.Joins:p.UptimeSeconds;
            long max=Math.Max(1,points.Max(V)),sum=points.Sum(V);
            label(joins?sum.ToString("N0"):Duration(sum),x,288,28,Mint,true);
            label($"Last {points.Length} "+(joins?new[]{"days","weeks","months"}[period]:"days"),x,330,13,Grey);
            int width=294/points.Length,baseline=H-156,available=baseline-390;
            for(int i=0;i<points.Length;i++){
                long val=V(points[i]);
                int size=(int)(val*(double)available/max),start=x+i*width;
                using var brush=new SolidBrush(i==points.Length-1?Mint:Blue);
                if(val>0)g.FillRectangle(brush,start,baseline-Math.Max(2,size),width-6,Math.Max(2,size));
                if(val>0)label(joins?val.ToString():$"{val/3600d:0.#}h",start-6,baseline-size-25,11,White,false,width+6,true);
            }
            stroke(x,baseline,x+294,baseline,Line);
            var format=joins&&period==2?"MMM yy":"MMM d";
            label(points[0].Start.ToString(format),x,baseline+6,12,Grey);
            label(points[^1].Start.ToString(format),x+241,baseline+6,12,Grey);
            return true;
        }
        return false;
    }
}


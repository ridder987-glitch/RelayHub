using System.Drawing.Drawing2D;
internal sealed partial class Dashboard {

    void DrawRelayChart(Graphics g,TextDraw label,Rule rule,PointDraw dot,int edge,HealthView? data){
        int left=48,width=edge-left-18,right=left+width,top=358,bottom=H-125;
        long[] up=data?.Upload??[],down=data?.Download??[];
        long peak=Math.Max(up.DefaultIfEmpty().Max(),down.DefaultIfEmpty().Max());
        bool active=data is {Score:>=0} && (up.Length>0||down.Length>0);
        Color cyan=C(0x37E9FA),yellow=C(0xFFE650);
        label("Relay traffic",left,294,17,White,true);
        label(active?"Peak   "+Rate(peak):"Last minute",right-225,295,14,Grey,false,225,true);
        int plot=left+102;
        void Series(long[] rates,string name,int x,Color color){
            dot(x+4,337,4,color);
            label(name+"   "+(active&&rates.Length>0?Rate(rates[^1]):"—"),x+15,324,14,color,true,width/2-15);
            if(!active||rates.Length==0)return;
            int count=Math.Min(60,rates.Length);
            var line=new PointF[count];
            for(int i=0;i<count;i++){
                float v=(float)rates[rates.Length-count+i]/Math.Max(peak,1);
                line[i]=new PointF(plot+(right-plot)*(60-count+i)/59f,bottom-(bottom-top)*v);
            }
            using var pen=new Pen(color,2.2f){LineJoin=LineJoin.Round};
            // Equal relay rates are common. Leave gaps so both traces stay visible.
            if(name=="Download")pen.DashStyle=DashStyle.Dash;
            if(count>1)g.DrawLines(pen,line);
            dot(right,(int)line[^1].Y,3,color);
        }
        int intervals=bottom-top<170?3:5;
        for(int i=0;i<=intervals;i++){
            int y=bottom-(bottom-top)*i/intervals;
            if(peak>0||i==0)label(Rate((long)Math.Round(peak*(double)i/intervals)),left,y-11,12,Grey,false,101);
            rule(plot,y,right,y,Line);
        }
        for(int i=0;i<=12;i++){
            int x=plot+(right-plot)*i/12;
            rule(x,top,x,bottom,Line);
        }
        Series(up,"Upload",left,cyan);Series(down,"Download",left+width/2,yellow);
        if(!active||peak==0){
            string message=data?.Score switch{null=>"Data unavailable",<0=>"Hosting paused",_=>active?"No relay traffic":"Waiting for a sample"};
            int cx=(plot+right)/2,cy=(top+bottom)/2;
            Box(g,cx-90,cy-17,180,34,8,PanelBg,Line);
            label(message,cx-90,cy-12,14,White,true,180,true);
        }
        label("60 s ago",plot,H-112,12,Grey);
        label("30 s ago",plot,H-112,12,Grey,false,right-plot,true);
        label("Now",right-28,H-112,12,Grey);
    }
}


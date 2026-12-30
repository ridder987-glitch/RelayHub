package net.relayhub.admin;

import android.graphics.*;
import android.view.View;
import android.widget.*;
import org.json.*;
import java.util.Locale;
import static net.relayhub.admin.AdminViews.*;

final class ServerSummary extends LinearLayout {
    final TextView[] values=new TextView[4];
    final TextView ping,quality,up,down,scale;
    final Traffic traffic;
    final MainActivity ui;
    ServerSummary(MainActivity a){
        super(a);ui=a;
        setOrientation(VERTICAL);
        String[] labels={"Health","CPU","Memory","Players"};
        for(int row=0;row<2;row++){
            LinearLayout line=a.add(this,a.row(),row*7);
            for(int j=0;j<2;j++){
                int i=row*2+j;
                LinearLayout cell=a.stretch(line,a.row(),j*7);
                cell.setBackground(a.surface(a.CARD,14,a.EDGE));a.pad(cell,8,9);
                LinearLayout text=a.stretch(cell,a.column(),6);
                a.add(text,a.label(labels[i],13,GREY,true),0);
                TextView value=a.add(text,a.line("—",19,WHITE),3);
                value.setAutoSizeTextTypeUniformWithConfiguration(11,19,1,android.util.TypedValue.COMPLEX_UNIT_SP);
                value.setMinHeight(a.dp(23));values[i]=value;
            }
        }
        LinearLayout card=a.add(this,a.column(),9);
        a.panel(card,false);a.pad(card,12,11);
        a.add(card,a.label("Relay traffic",16,WHITE,true),0);
        LinearLayout legend=a.add(card,a.row(),7);
        up=a.stretch(legend,a.label("",13,MINT,true),0);
        down=a.stretch(legend,a.label("",13,GOLD,true),4);
        traffic=new Traffic();card.addView(traffic,FILL,a.dp(84));
        scale=a.add(card,a.label("",12,GREY,false),0);
        LinearLayout connection=a.add(this,a.row(),9);
        a.panel(connection,false);a.pad(connection,10,10);
        LinearLayout reading=a.stretch(connection,a.column(),10);
        a.add(reading,a.label("Avg. relay ping",14,GREY,true),0);
        ping=a.add(reading,a.label("",22,WHITE,true),3);
        quality=a.add(reading,a.label("",14,MINT,true),2);
    }
    void update(JSONObject h,int players,double ms){
        int score=h==null?-1:h.optInt("score",-1);
        double cpu=h==null?-1:h.optDouble("cpu",-1);
        long ram=h==null?-1:h.optLong("memory",-1);
        values[0].setText(score<0?"—":score+" / 100");
        values[1].setText(cpu<0?"—":String.format(Locale.getDefault(),"%.1f%%",cpu));
        values[2].setText(ram<0?"—":MainActivity.size(ram));
        values[3].setText(players<0?"—":String.valueOf(players));
        ping.setText(MainActivity.pingText(ms));
        quality.setText(MainActivity.qualityOf(ms));
        quality.setTextColor(MainActivity.pingColor(ms));
        traffic.set(h==null?null:h.optJSONArray("upload"),h==null?null:h.optJSONArray("download"));
    }
    final class Traffic extends View{
        final long[][] data=new long[2][60];
        final Paint p=new Paint(Paint.ANTI_ALIAS_FLAG);
        final Path line=new Path();
        final DashPathEffect dash=new DashPathEffect(new float[]{ui.dp(5),ui.dp(4)},0);
        int samples;
        long peak;
        Traffic(){super(ServerSummary.this.ui);setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO);}
        void set(JSONArray a,JSONArray b){
            samples=a==null||b==null?0:Math.min(60,Math.min(a.length(),b.length()));
            peak=0;
            for(int i=0;i<samples;i++){
                data[0][i]=Math.max(0,a.optLong(a.length()-samples+i));
                data[1][i]=Math.max(0,b.optLong(b.length()-samples+i));
                peak=Math.max(peak,Math.max(data[0][i],data[1][i]));
            }
            up.setText("↑ Upload  "+rate(0));down.setText("↓ Download  "+rate(1));
            scale.setText(samples==0?"Waiting for samples":samples+" s   ·   Peak "+MainActivity.size(peak)+"/s");
            invalidate();
        }
        String rate(int n){return samples==0?"—":MainActivity.size(data[n][samples-1])+"/s";}
        protected void onDraw(Canvas c){
            int pad=ui.dp(6),w=getWidth()-2*pad,h=getHeight()-2*pad;
            c.translate(pad,pad);
            p.setStyle(Paint.Style.STROKE);p.setStrokeWidth(1);p.setColor(ui.EDGE);
            for(int i=0;i<=4;i++)c.drawLine(0,h*i/4f,w,h*i/4f,p);
            for(int i=0;i<=10;i++)c.drawLine(w*i/10f,0,w*i/10f,h,p);
            for(int n=0;n<2&&samples>0;n++){
                p.setColor(n==0?MINT:GOLD);
                p.setStrokeWidth(ui.dp(n==0?3:2));p.setPathEffect(n==0?null:dash);
                line.reset();float y=0;
                for(int i=0;i<samples;i++){
                    float x=w*(60-samples+i)/59f;
                    y=h-h*(float)data[n][i]/Math.max(1,peak);
                    if(i==0)line.moveTo(x,y);else line.lineTo(x,y);
                }
                c.drawPath(line,p);p.setPathEffect(null);
                c.drawCircle(w,y,ui.dp(n==0?3:1),p);
            }
        }
    }
}

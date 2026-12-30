package net.relayhub.admin;

import android.graphics.Canvas;
import android.graphics.Paint;
import android.os.Build;
import android.view.Gravity;
import android.view.View;
import android.widget.LinearLayout;
import android.widget.TextView;

import org.json.JSONArray;
import org.json.JSONObject;
import java.time.Instant;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.util.Locale;

import static net.relayhub.admin.AdminViews.*;

/** A read-only page fed by the dashboard's authenticated status snapshots. */
final class DiagnosticsViews extends LinearLayout {
    private final MainActivity ui;
    private final Runnable close;
    private Runnable unregister;
    private final TextView freshness, missing, score, summary, cpu, memory, up, down, scale;
    private final LinearLayout body, alerts, failures, connections;
    private final Ring gauge;
    private final Traffic chart;
    private final DateTimeFormatter date = DateTimeFormatter.ofPattern("MMM d  HH:mm:ss")
            .withZone(ZoneId.systemDefault());
    private JSONArray history;
    private int limit = 8;

    DiagnosticsViews(MainActivity ui,Runnable close) {
        super(ui);
        this.ui = ui;
        this.close = close;
        setBackgroundColor(ui.BG);
        setOrientation(VERTICAL);
        LinearLayout header = ui.add(this,ui.row(),0);
        ui.pad(header,14,7);
        LinearLayout title = ui.stretch(header,ui.column(),0);
        ui.add(title,ui.label("Diagnostics",21,WHITE,true),0);
        freshness = ui.add(title,ui.label("",13,MINT,true),3);
        ui.add(header,ui.action("Done",BLUE,close),0);
        missing = ui.add(this,ui.note("Update the Windows server to view diagnostics here."),8);
        ui.pad(missing,16,12);
        body = ui.column();
        ui.pad(body,12,6);
        addView(ui.scroll(body),new LayoutParams(FILL,0,1));

        Pair top = ui.add(body,new Pair(),0);
        LinearLayout health = card(top);
        LinearLayout heading = ui.add(health,ui.row(),0);
        gauge = new Ring();
        heading.addView(gauge,ui.dp(74),ui.dp(74));
        LinearLayout reading = ui.stretch(heading,ui.column(),14);
        ui.add(reading,ui.label("Server health",16,WHITE,true),0);
        score = ui.add(reading,ui.label("",22,MINT,true),4);
        summary = ui.add(health,ui.note(""),12);
        LinearLayout resources = ui.add(health,ui.row(),14);
        cpu = metric(resources,"Server CPU",0,WHITE);
        memory = metric(resources,"Server RAM",10,WHITE);

        LinearLayout traffic = card(top);
        ui.add(traffic,ui.label("Relay traffic",17,WHITE,true),0);
        LinearLayout legend = ui.add(traffic,ui.row(),12);
        up = metric(legend,"↑ Upload",0,MINT);
        down = metric(legend,"↓ Download",10,BLUE);
        chart = new Traffic();
        traffic.addView(chart,FILL,ui.dp(94));
        scale = ui.add(traffic,ui.note(""),0);
        Pair issues = ui.add(body,new Pair(),12);
        alerts = card(issues);
        failures = card(issues);
        connections = ui.add(body,ui.column(),12);
        ui.panel(connections,false);
    }

    @Override protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        if (Build.VERSION.SDK_INT >= 33) {
            android.window.OnBackInvokedCallback back = close::run;
            android.window.OnBackInvokedDispatcher dispatcher = ui.getOnBackInvokedDispatcher();
            dispatcher.registerOnBackInvokedCallback(android.window.OnBackInvokedDispatcher.PRIORITY_DEFAULT,back);
            unregister = () -> dispatcher.unregisterOnBackInvokedCallback(back);
        }
    }

    @Override protected void onDetachedFromWindow() {
        if (unregister != null) unregister.run();
        unregister = null;
        super.onDetachedFromWindow();
    }

    /** Change the columns at measurement time, including when a fold opens or closes. */
    private final class Pair extends LinearLayout {
        Pair() { super(DiagnosticsViews.this.ui); setOrientation(VERTICAL); }
        @Override protected void onMeasure(int w,int h) {
            boolean wide = MeasureSpec.getSize(w) >= ui.dp(576)*Math.max(1,getResources().getConfiguration().fontScale);
            int direction = wide ? HORIZONTAL : VERTICAL;
            if (direction != getOrientation()) {
                setOrientation(direction);
                for (int i=0;i<getChildCount();i++) {
                    LayoutParams p = (LayoutParams)getChildAt(i).getLayoutParams();
                    p.weight = wide ? 1 : 0;
                    p.width = wide ? 0 : FILL;
                    p.height = wide ? FILL : WRAP;
                    p.topMargin = wide ? 0 : ui.dp(i*12);
                    p.setMarginStart(wide ? ui.dp(i*12) : 0);
                    getChildAt(i).setLayoutParams(p);
                }
            }
            super.onMeasure(w,h);
        }
    }

    private LinearLayout card(Pair pair) {
        LinearLayout card = ui.add(pair,ui.column(),pair.getChildCount()==0 ? 0 : 12);
        ui.panel(card,false);
        return card;
    }

    private TextView metric(LinearLayout row,String title,int gap,int color) {
        LinearLayout cell = ui.stretch(row,ui.column(),gap);
        ui.add(cell,ui.label(title,13,color==WHITE ? GREY : color,true),0);
        return ui.add(cell,ui.label("—",16,WHITE,true),4);
    }

    static int scoreColor(int value) { return value < 0 ? GREY : value >= 85 ? MINT : value >= 60 ? GOLD : PINK; }

    void update(JSONObject health,boolean current,boolean live) {
        freshness.setText(!current ? "Last known data" : live ? "Live updates" : "Hosting paused");
        freshness.setTextColor(current && live ? MINT : GOLD);
        missing.setVisibility(health==null ? VISIBLE : GONE);
        body.setVisibility(health==null ? GONE : VISIBLE);
        if (health==null) return;
        gauge.value = health.optInt("score",-1);
        gauge.invalidate();
        score.setText(gauge.value<0 ? (live ? "—" : "Paused") : gauge.value+" / 100");
        score.setTextColor(scoreColor(gauge.value));
        summary.setText(health.optString("summary",""));
        double usage = health.optDouble("cpu",-1);
        cpu.setText(usage<0 ? "—" : String.format(Locale.getDefault(),"%.1f%%",usage));
        long bytes = health.optLong("memory",-1);
        memory.setText(bytes<0 ? "—" : MainActivity.size(bytes));
        chart.set(health.optJSONArray("upload"),health.optJSONArray("download"));
        JSONArray warnings = health.optJSONArray("alerts");
        JSONArray causes = health.optJSONArray("failures");
        if (changed(alerts,warnings)) {
            ui.add(alerts,ui.label("Connection alerts",17,WHITE,true),0);
            if (warnings==null || warnings.length()==0) ui.add(alerts,ui.note("No recent alerts."),10);
            else {
                for (int i=0;i<warnings.length();i++)
                    ui.add(alerts,ui.label(warnings.optString(i),14,GOLD,true),10);
                ui.add(alerts,ui.note("An IP address can represent several players on one network."),10);
            }
        }
        if (changed(failures,causes)) {
            ui.add(failures,ui.label("Connection failures",17,WHITE,true),0);
            ui.add(failures,ui.note("Last 15 minutes"),5);
            if (causes==null || causes.length()==0) ui.add(failures,ui.note("No failures recorded."),10);
            else for (int i=0;i<causes.length();i++) {
                JSONObject row = causes.optJSONObject(i);
                if (row==null) continue;
                LinearLayout line = ui.add(failures,ui.row(),10);
                ui.stretch(line,ui.label(row.optString("cause"),14,WHITE,false),0);
                ui.add(line,ui.label("  "+row.optInt("count"),15,PINK,true),0);
            }
        }
        history = health.optJSONArray("connections");
        if (changed(connections,history)) drawHistory();
    }

    private boolean changed(LinearLayout section,JSONArray values) {
        String signature = values==null ? "" : values.toString();
        if (signature.equals(section.getTag())) return false;
        section.setTag(signature);
        section.removeAllViews();
        return true;
    }

    private void drawHistory() {
        connections.removeAllViews();
        ui.add(connections,ui.label("Player history",17,WHITE,true),0);
        int n = history==null ? 0 : history.length();
        if (n==0) {
            ui.add(connections,ui.note("No connections in the last 7 days."),8);
            return;
        }
        ui.add(connections,ui.note("Latest "+n+" events in the last 7 days. Times are local to this phone."),6);
        for (int i=0;i<Math.min(n,limit);i++) {
            JSONObject item = history.optJSONObject(i);
            if (item==null) continue;
            LinearLayout row = ui.add(connections,ui.column(),11);
            row.setBackground(ui.surface(ui.BG,10,0));
            ui.pad(row,12,11);
            ui.add(row,ui.label(item.optString("event")+"   ·   "+item.optString("role"),15,WHITE,true),0);
            ui.add(row,ui.note(item.optString("ip")+"   ·   "+item.optString("room")),5);
            long seconds = item.optLong("seconds");
            double ping = item.optDouble("ping",-1);
            String time = date.format(Instant.ofEpochMilli(item.optLong("at")));
            ui.add(row,ui.label(time+(seconds>0 ? "   ·   "+MainActivity.duration(seconds) : ""),13,GREY,false),5);
            if (ping>=0) ui.add(row,ui.label(MainActivity.pingText(ping)+(ping>=150 ? "   ·   High latency" : ""),
                    14,ping>=150 ? GOLD : MINT,true),5);
        }
        if (n>limit || limit>8) {
            boolean more = n>limit;
            ui.add(connections,ui.action(more ? "Show more" : "Show fewer",BLUE,() -> {
                limit = more ? limit+8 : 8;
                drawHistory();
            }),12);
        }
    }

    private final class Ring extends View {
        final Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
        int value;
        Ring() { super(DiagnosticsViews.this.ui); setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO); }
        @Override protected void onDraw(Canvas c) {
            float r = getWidth()/2f, inset = ui.dp(5);
            p.setStyle(Paint.Style.STROKE);
            p.setStrokeWidth(ui.dp(7));
            p.setStrokeCap(Paint.Cap.ROUND);
            p.setColor(ui.EDGE);
            c.drawCircle(r,r,r-inset,p);
            if (value<0) return;
            p.setColor(scoreColor(value));
            c.drawArc(inset,inset,2*r-inset,2*r-inset,-90,3.6f*value,false,p);
            p.setStrokeWidth(ui.dp(2));
            float[] pattern = {-16,0,-8,0,-4,-10,2,10,7,0,16,0};
            for (int i=0;i<pattern.length-2;i+=2)
                c.drawLine(r+pattern[i]*r/37,r+pattern[i+1]*r/37,r+pattern[i+2]*r/37,r+pattern[i+3]*r/37,p);
        }
    }

    /** One shared scale, mirrored at zero so identical upload and download remain visible. */
    private final class Traffic extends View {
        final Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
        final long[] send = new long[60], receive = new long[60];
        long peak;
        int samples;
        Traffic() { super(DiagnosticsViews.this.ui); setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO); }
        void set(JSONArray a,JSONArray b) {
            samples = a==null || b==null ? 0 : Math.min(60,Math.min(a.length(),b.length()));
            peak = 0;
            for (int i=0;i<samples;i++) {
                send[i] = Math.max(0,a.optLong(a.length()-samples+i));
                receive[i] = Math.max(0,b.optLong(b.length()-samples+i));
                peak = Math.max(peak,Math.max(send[i],receive[i]));
            }
            up.setText(samples==0 ? "—" : MainActivity.size(send[samples-1])+"/s");
            down.setText(samples==0 ? "—" : MainActivity.size(receive[samples-1])+"/s");
            scale.setText(samples==0 ? "Waiting for samples" :
                    samples+" s   ·   Peak "+MainActivity.size(peak)+"/s");
            invalidate();
        }
        @Override protected void onDraw(Canvas c) {
            int width = getWidth();
            float center = getHeight()/2f;
            p.setColor(ui.EDGE);
            p.setStrokeWidth(ui.dp(1));
            c.drawLine(0,center,width,center,p);
            for (int i=0;i<=4;i++) c.drawLine(width*i/4f,ui.dp(8),width*i/4f,getHeight()-ui.dp(8),p);
            float step = width/60f;
            p.setStrokeWidth(Math.max(1,step*.73f));
            p.setStrokeCap(Paint.Cap.ROUND);
            float amplitude = (center-ui.dp(8))/Math.max(1,peak);
            for (int i=0;i<samples;i++) {
                float x = width-(samples-i-.5f)*step;
                p.setColor(MINT);
                float y = center-step*.55f;
                c.drawLine(x,y,x,y-send[i]*amplitude,p);
                p.setColor(BLUE);
                y = center+step*.55f;
                c.drawLine(x,y,x,y+receive[i]*amplitude,p);
            }
        }
    }
}

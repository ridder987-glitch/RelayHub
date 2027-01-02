package net.relayhub.admin;

import android.app.AlarmManager;
import android.app.PendingIntent;
import android.appwidget.AppWidgetManager;
import android.appwidget.AppWidgetProvider;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.os.Build;
import android.os.Bundle;
import android.os.SystemClock;
import android.util.SizeF;
import android.widget.RemoteViews;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.LinkedHashMap;
import java.util.Locale;
import java.util.Map;

/** The launcher receives aggregate numbers only. All network I/O belongs to the app. */
public final class StatusWidget extends AppWidgetProvider {
    private static final long MAX_AGE = 120000L;
    private static final int WIDE = 220;
    private static final String EXPIRE = "net.relayhub.admin.WIDGET_EXPIRE";

    private static SharedPreferences cache(Context c) {
        return c.getSharedPreferences("widget_status",Context.MODE_PRIVATE);
    }

    /** timestampMs is the time of the check in Unix milliseconds, never the time of a redraw. */
    public static synchronized void update(Context c, String status, int rooms, int players, long timestampMs) {
        SharedPreferences data = cache(c);
        if (!"online".equals(status) && !"paused".equals(status) && !"lockdown".equals(status) && !"offline".equals(status)) {
            // A logout or unrecognized response cannot leave a previous account's data visible.
            data.edit().clear().apply();
        } else {
            long now = System.currentTimeMillis();
            long previous = data.getLong("checked",0L);
            if (timestampMs > 0 && timestampMs < previous && previous <= now) return;
            boolean playing = "online".equals(status);
            data.edit().putString("state",status).putLong("checked",Math.max(0L,timestampMs))
                .putInt("rooms",playing ? Math.max(0,rooms) : 0)
                .putInt("players",playing ? Math.max(0,players) : 0).apply();
        }
        refresh(c);
    }

    @Override public void onUpdate(Context c, AppWidgetManager manager, int[] ids) {
        render(c,manager,ids);
    }

    @Override public void onAppWidgetOptionsChanged(Context c, AppWidgetManager manager, int id, Bundle options) {
        render(c,manager,new int[]{id});
    }

    @Override public void onReceive(Context c, Intent intent) {
        if (EXPIRE.equals(intent.getAction())) refresh(c);
        else super.onReceive(c,intent);
    }

    @Override public void onDisabled(Context c) { alarm(c,0); }

    private static void refresh(Context c) {
        AppWidgetManager manager = AppWidgetManager.getInstance(c);
        if (manager != null)
            render(c,manager,manager.getAppWidgetIds(new ComponentName(c,StatusWidget.class)));
    }

    private static void alarm(Context c,long delay) {
        AlarmManager alarms = (AlarmManager)c.getSystemService(Context.ALARM_SERVICE);
        if (alarms == null) return;
        Intent action = new Intent(c,StatusWidget.class).setAction(EXPIRE);
        PendingIntent pending = PendingIntent.getBroadcast(c,0,action,PendingIntent.FLAG_IMMUTABLE);
        // Inexact, non-waking and shared by all copies. No exact alarm permission or network work.
        if (delay > 0) alarms.set(AlarmManager.ELAPSED_REALTIME,SystemClock.elapsedRealtime()+delay,pending);
        else alarms.cancel(pending);
    }

    private static synchronized void render(Context c,AppWidgetManager manager,int[] ids) {
        if (ids == null || ids.length == 0) return;
        Snapshot data = new Snapshot(cache(c));
        Intent launch = new Intent(c,MainActivity.class).setAction(Intent.ACTION_MAIN)
            .addCategory(Intent.CATEGORY_LAUNCHER)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
        PendingIntent open = PendingIntent.getActivity(c,0,launch,PendingIntent.FLAG_IMMUTABLE);
        RemoteViews compact = data.view(c,false,open);
        RemoteViews wide = data.view(c,true,open);
        if (Build.VERSION.SDK_INT >= 31) {
            // The host chooses a layout immediately during folding, multi-window or a grid resize.
            Map<SizeF,RemoteViews> sizes = new LinkedHashMap<>();
            sizes.put(new SizeF(110,100),compact);
            sizes.put(new SizeF(WIDE,100),wide);
            manager.updateAppWidget(ids,new RemoteViews(sizes));
        } else {
            for (int id : ids) {
                Bundle options = manager.getAppWidgetOptions(id);
                int min = options.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH,110);
                int max = options.getInt(AppWidgetManager.OPTION_APPWIDGET_MAX_WIDTH,min);
                if (min >= WIDE) manager.updateAppWidget(id,wide);
                else if (max < WIDE) manager.updateAppWidget(id,compact);
                else manager.updateAppWidget(id,new RemoteViews(wide,compact));
            }
        }
        alarm(c,data.remaining);
    }

    private static final class Snapshot {
        final String state, rooms, players, time;
        final int accent;
        final long remaining;

        Snapshot(SharedPreferences data) {
            long stamp = data.getLong("checked",0L);
            long age = System.currentTimeMillis()-stamp;
            String code = data.getString("state","unknown");
            boolean unknown = stamp <= 0 || "unknown".equals(code);
            boolean stale = !unknown && (age < 0 || age >= MAX_AGE);
            remaining = unknown || stale ? 0 : MAX_AGE-age;
            boolean counts = remaining > 0 && ("online".equals(code) || "paused".equals(code) || "lockdown".equals(code));
            rooms = counts ? Integer.toString(data.getInt("rooms",0)) : "—";
            players = counts ? Integer.toString(data.getInt("players",0)) : "—";
            if (unknown) { state = "No data"; accent = 0xffa9bdd2; }
            else if (stale) { state = "Stale"; accent = 0xffffcb70; }
            else if ("online".equals(code)) { state = "Online"; accent = 0xff5ee8c5; }
            else if ("lockdown".equals(code)) { state = "Locked"; accent = 0xffffa1a9; }
            else if ("paused".equals(code)) { state = "Paused"; accent = 0xffffcb70; }
            else { state = "Offline"; accent = 0xfff8a7ad; }
            time = unknown ? "" : new SimpleDateFormat("MMM d, HH:mm",Locale.getDefault()).format(new Date(stamp));
        }

        RemoteViews view(Context c,boolean wide,PendingIntent open) {
            RemoteViews v = new RemoteViews(c.getPackageName(),wide ? R.layout.widget_status_wide : R.layout.widget_status);
            v.setTextViewText(R.id.widget_state,state);
            v.setTextColor(R.id.widget_state,accent);
            v.setTextViewText(R.id.widget_rooms,rooms);
            v.setTextViewText(R.id.widget_players,players);
            String checked = time.isEmpty() ? "Open app" : wide ? "Checked  ·  "+time : time;
            v.setTextViewText(R.id.widget_time,checked);
            String counts = "—".equals(players) ? "" : ", "+players+" relay players, "+rooms+" rooms";
            v.setContentDescription(R.id.widget_root,"RelayHub, "+state+counts+
                (time.isEmpty() ? "" : ", last checked "+time)+". Open app.");
            v.setOnClickPendingIntent(R.id.widget_root,open);
            return v;
        }
    }
}

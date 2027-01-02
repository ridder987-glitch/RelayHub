package net.relayhub.admin;

import android.content.Context;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import org.json.JSONObject;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;

/** One stream of snapshots for the visible dashboard. Only status reads are retried. */
final class AdminSession {
    private final AdminClient client;
    private final Context app;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    private final Runnable tick = this::poll;
    private MainActivity screen;
    private Future<?> read;
    private int generation, failures, operationId;
    private final Runnable expire = () -> logout(true);
    private long deadline;
    private boolean closed;
    JSONObject state;
    String host, problem = "", message = "", username = "";
    boolean authenticated, updating, settingsSaved;
    // Retained across rotation so a dismissed prompt stays dismissed.
    boolean autoUnlockPending = true;
    String settingsNotice;
    long received;
    final float[] rate = new float[18];
    private long lastUptime, lastBytes;
    int sampleCount;

    private void clearRate() {
        sampleCount = 0;
        lastBytes = lastUptime = 0;
    }

    private void sample(JSONObject result) {
        long uptime = result.optLong("uptime");
        long bytes = result.optJSONObject("stats").optLong("bytes");
        long elapsed = uptime-lastUptime;
        if (!result.optBoolean("live") || elapsed < 0 || elapsed > 15000 || bytes < lastBytes)
            clearRate();
        if (lastUptime > 0 && elapsed < 1000) return;
        if (lastUptime > 0) {
            System.arraycopy(rate,1,rate,0,rate.length-1);
            rate[rate.length-1] = (bytes-lastBytes)*1000f/elapsed;
            sampleCount = Math.min(rate.length,sampleCount+1);
        }
        lastUptime = uptime;
        lastBytes = bytes;
    }

    AdminSession(Context context) {
        app=context.getApplicationContext();
        client = new AdminClient(context.getApplicationContext());
        authenticated = client.authenticated();
        host = client.host();
    }

    void attach(MainActivity activity) {
        screen = activity;
        ui.removeCallbacks(expire);
        if (deadline != 0 && SystemClock.elapsedRealtime() >= deadline) logout(true);
        deadline = 0;
        received = 0;  // Never act on a snapshot left in the background.
        refresh();
        poll();
    }

    void detach(boolean close) {
        screen = null;
        cancelReads();
        ui.removeCallbacks(expire);
        if (!close) {
            deadline = SystemClock.elapsedRealtime()+60000;
            ui.postDelayed(expire,60000);
        } else {
            closed = true;
            worker.execute(client::logout);
            worker.shutdown();
        }
    }

    private void cancelReads() {
        ui.removeCallbacks(tick);
        generation++;
        if (read != null) read.cancel(true);
        read = null;
    }

    boolean current() {
        return !updating && problem.isEmpty() && state != null && received > 0
                && SystemClock.elapsedRealtime() - received < 15000;
    }

    private void refresh() {
        if (screen != null) screen.render();
    }

    private void schedule() {
        if (screen != null && authenticated) {
            ui.removeCallbacks(tick);
            long delay=failures==0&&screen.diagnosticsVisible()?1000L:Math.min(30000,5000L << Math.max(0,failures-1));
            ui.postDelayed(tick,delay);
        }
    }

    private void accept(JSONObject result) throws Exception {
        result.getBoolean("live");
        result.getJSONObject("stats").getJSONObject("admin").getJSONObject("history");
        if (!result.isNull("error") && !result.optString("error").isEmpty())
            throw new Exception(result.optString("error"));
        sample(result);
        if(!LiveMonitor.running){
            org.json.JSONArray players=result.getJSONObject("stats").getJSONObject("admin").optJSONArray("players");
            org.json.JSONArray rooms=result.getJSONObject("stats").optJSONArray("rooms");
            int active=0;
            if(players!=null)for(int i=0;i<players.length();i++){
                JSONObject player=players.optJSONObject(i);
                if(player!=null&&"Relaying".equals(player.optString("state")))active++;
            }
            StatusWidget.update(app,result.optBoolean("lockdown")?"lockdown":result.optBoolean("live")?"online":"paused",rooms==null?0:rooms.length(),active,System.currentTimeMillis());
        }
        state = result;
        received = SystemClock.elapsedRealtime();
        failures = 0;
        problem = "";
    }

    private void failed(Exception failure) {
        received = 0;
        failures = Math.min(failures + 1, 4);
        if (!client.authenticated()) {
            clearRate();
            authenticated = false;
            state = null;
        }
        String cause = failure instanceof java.io.IOException ? failure.getMessage() : null;
        problem = cause == null || cause.isEmpty()
                ? (authenticated ? "Couldn’t confirm the server response." : "Sign in failed. Check your username, password and connection.") : cause;
    }

    void poll() {
        if (closed || screen == null || updating || !authenticated || read != null) return;
        ui.removeCallbacks(tick);
        final int token = ++generation;
        read = worker.submit(() -> {
            JSONObject value = null;
            Exception error = null;
            try { value = client.status(); } catch (Exception e) { error = e; }
            final JSONObject result = value;
            final Exception failure = error;
            ui.post(() -> {
                if (token != generation || closed) return;
                read = null;
                try {
                    if (failure != null) throw failure;
                    accept(result);
                } catch (Exception e) {
                    failed(e);
                }
                refresh();
                schedule();
            });
        });
    }

    void login(String name, String password) {
        username = name.trim();
        String account = username;
        change(() -> { client.login(account,password); return null; }, "");
    }

    void startMonitor(){
        if(!authenticated||closed||updating||screen==null)return;
        change(()->{ LiveMonitor.authorize(app,client);return null; },"",false,true);
    }

    void logout(boolean expired) {
        if (closed) return;
        deadline = 0;
        cancelReads();
        operationId++;
        boolean hadSession = authenticated;
        if(!LiveMonitor.running)StatusWidget.update(app,"unknown",0,0,0);
        settingsNotice = null;
        clearRate();
        state = null;
        authenticated = updating = false;
        problem = expired && hadSession ? "Signed out after a minute in the background." : "";
        message = "";
        worker.execute(client::logout);
        refresh();
    }

    void command(String command, String success) {
        if (!current()) {
            message = "Refresh first and check the current server state.";
            refresh();
            poll();
            return;
        }
        change(() -> {
            JSONObject response=client.command(command);
            if (command.startsWith("protection ") && !command.equals(Protection.command(Protection.read(response)))) {
                throw new java.io.IOException("Couldn’t confirm protection settings. Refresh to verify.");
            }
            if ("lockdown".equals(command) || "restore".equals(command)) {
                boolean locked="lockdown".equals(command);
                if (!Boolean.valueOf(locked).equals(response.opt("lockdown")) ||
                    !Boolean.valueOf(!locked).equals(response.opt("live"))) {
                    throw new java.io.IOException("Couldn’t confirm hosting status. Refresh to verify.");
                }
            }
            return response;
        }, success);
    }

    void settings(String action, String password, String replacement, String success) {
        if (!current() || !authenticated) {
            message = "Refresh the phone settings before making changes.";
            refresh();
            poll();
            return;
        }
        change(() -> {
            client.settings(action,password,replacement);
            if ("password".equals(action)) client.logout();
            return null;
        },success,true);
    }

    private interface Operation { JSONObject run() throws Exception; }

    private void change(Operation operation, String success) {
        change(operation,success,false);
    }

    private void change(Operation operation, String success, boolean settings) {
        change(operation,success,settings,false);
    }

    private void change(Operation operation, String success, boolean settings,boolean monitor) {
        if (closed || updating) return;
        cancelReads();
        final int request = ++operationId;
        updating = true;
        problem = "";
        refresh();
        worker.execute(() -> {
            JSONObject value = null;
            Exception error = null;
            try { value = operation.run(); } catch (Exception e) { error = e; }
            final JSONObject result = value;
            final Exception failure = error;
            final boolean linked = client.authenticated();
            final String address = client.host();
            ui.post(() -> {
                if (closed || request != operationId) {
                    if(monitor&&failure==null)LiveMonitor.disable(app,client);
                    return;
                }
                authenticated = linked;
                host = address;
                updating = false;
                try {
                    if (failure != null) throw failure;
                    if(monitor){
                        if(screen==null||!linked||!screen.beginMonitoring())LiveMonitor.disable(app,client);
                    }else if (result == null) {
                        if (!linked || !settings) state = null;
                        if (!linked) clearRate();
                        received = failures = 0;
                    } else accept(result);
                    if (!settings) message = success;
                } catch (Exception e) {
                    failed(e);
                }
                if (settings) {
                    settingsSaved = problem.isEmpty();
                    settingsNotice = settingsSaved ? success : problem;
                }
                refresh();
                if (result == null && problem.isEmpty()) poll();
                else schedule();
            });
        });
    }
}

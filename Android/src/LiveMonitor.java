package net.relayhub.admin;

import android.app.*;
import android.content.*;
import android.net.*;
import android.os.*;
import org.json.JSONObject;

/** An explicitly enabled, read-only stream, independent of the admin login. */
public final class LiveMonitor extends Service {
    static final String STATUS="monitor", PLAYERS="players", HEALTH="health";
    private static final String STOP="stop";
    private static final int ONGOING=41, EVENTS=42, AVAILABILITY=43;
    static volatile boolean running;
    private final Handler main=new Handler(Looper.getMainLooper());
    private AdminClient client;
    private NotificationManager manager;
    private Thread worker;
    private volatile boolean closing;
    private String epoch="";
    private long cursor, firstFailure;
    private int retries, arrivals, departures, direct;
    private boolean offline, batching;
    private boolean snapshot;
    private String pendingState, pendingTitle, pendingSummary;
    private int pendingRooms,pendingPlayers;
    private long pendingTime;
    private boolean scheduled;
    private static final java.util.concurrent.ExecutorService grants=java.util.concurrent.Executors.newSingleThreadExecutor();
    static void authorize(Context context,AdminClient client)throws Exception{
        try{
            grants.submit(()->{client.enableWatch();prefs(context).edit().remove("pendingStop").apply();return true;}).get();
        }catch(java.util.concurrent.ExecutionException error){
            throw new java.io.IOException("Couldn’t enable alerts. Check server access and version 0.7 or later.",error);
        }
    }
    static void disable(Context context,AdminClient client){
        Context app=context.getApplicationContext();
        SharedPreferences original=prefs(app);original.edit().putBoolean("pendingStop",true).apply();
        grants.execute(()->{
            if(client.endWatch())original.edit().remove("pendingStop").apply();
            else new Handler(Looper.getMainLooper()).post(()->android.widget.Toast.makeText(app,
                "Stopped locally. Retry removing monitor access in Alerts & widget.",android.widget.Toast.LENGTH_LONG).show());
        });
    }

    static SharedPreferences prefs(Context context){
        return context.getSharedPreferences("live_monitor_"+Profile.id(context),MODE_PRIVATE);
    }
    static void stop(Context c){
        if(running)c.startService(new Intent(c,LiveMonitor.class).setAction(STOP));
    }
    @Override public IBinder onBind(Intent i){return null;}
    @Override public void onCreate(){
        super.onCreate();
        client=new AdminClient(this);
        manager=getSystemService(NotificationManager.class);
        manager.createNotificationChannel(new NotificationChannel(STATUS,"Live monitoring",NotificationManager.IMPORTANCE_LOW));
        manager.createNotificationChannel(new NotificationChannel(PLAYERS,"Player connections",NotificationManager.IMPORTANCE_DEFAULT));
        manager.createNotificationChannel(new NotificationChannel(HEALTH,"Server availability",NotificationManager.IMPORTANCE_HIGH));
    }
    private Notification notification(String channel,String title,String detail){
        PendingIntent open=PendingIntent.getActivity(this,0,new Intent(this,MainActivity.class)
            .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP|Intent.FLAG_ACTIVITY_SINGLE_TOP),PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder n=new Notification.Builder(this,channel).setSmallIcon(R.drawable.notify)
            .setColor(0xFF39CEB0).setContentTitle(title).setContentText(detail).setContentIntent(open)
            .setVisibility(Notification.VISIBILITY_PRIVATE).setStyle(new Notification.BigTextStyle().bigText(detail));
        if(STATUS.equals(channel)){
            PendingIntent end=PendingIntent.getService(this,1,new Intent(this,LiveMonitor.class)
                .setAction(STOP),PendingIntent.FLAG_IMMUTABLE);
            n.setOnlyAlertOnce(true).setOngoing(true).setShowWhen(false)
                .addAction(new Notification.Action.Builder(android.graphics.drawable.Icon.createWithResource(this,
                    android.R.drawable.ic_menu_close_clear_cancel),"Stop monitoring",end).build());
        }else n.setAutoCancel(true);
        return n.build();
    }
    private void post(int id,String channel,String title,String detail){
        if(!closing&&manager.areNotificationsEnabled())
            manager.notify(id,notification(channel,title,detail));
    }
    @Override public int onStartCommand(Intent intent,int flags,int id){
        if(intent!=null&&STOP.equals(intent.getAction())){
            finishMonitor(true);
            return START_NOT_STICKY;
        }
        if(!prefs(this).getBoolean("enabled",false)||closing){
            stopSelf();return START_NOT_STICKY;
        }
        if(worker==null){
            startForeground(ONGOING,notification(STATUS,"RelayHub","Connecting to your server…"));
            running=true;
            worker=new Thread(this::listen,"server-monitor");
            worker.start();
        }
        return START_STICKY;
    }
    private void finishMonitor(boolean revoke){
        prefs(this).edit().putBoolean("enabled",false).apply();
        shutdown();
        StatusWidget.update(this,"unknown",0,0,0);
        if(revoke)disable(this,client);
        stopForeground(STOP_FOREGROUND_REMOVE);
        stopSelf();
    }
    private void shutdown(){
        if(closing)return;
        closing=true;running=false;
        main.removeCallbacksAndMessages(null);
        if(worker!=null)worker.interrupt();
        new Thread(client::cancelWatch,"disconnect-monitor").start();
    }
    @Override public void onDestroy(){shutdown();super.onDestroy();}
    private boolean phoneOnline(){
        ConnectivityManager network=getSystemService(ConnectivityManager.class);
        NetworkCapabilities caps=network.getNetworkCapabilities(network.getActiveNetwork());
        return caps!=null&&caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)
            &&!getSystemService(PowerManager.class).isDeviceIdleMode();
    }
    // Coalesce rapid replay or join bursts before crossing into the launcher.
    private void status(String state,int rooms,int players,long at,String title,String summary){
        if(closing)return;
        pendingState=state;pendingRooms=rooms;pendingPlayers=players;
        pendingTime=at;pendingTitle=title;pendingSummary=summary;
        if(scheduled)return;
        scheduled=true;
        main.postDelayed(()->{
            scheduled=false;
            if(closing)return;
            StatusWidget.update(this,pendingState,pendingRooms,pendingPlayers,pendingTime);
            post(ONGOING,STATUS,pendingTitle,pendingSummary);
        },200);
    }
    static boolean reportOutage(int failures,long elapsed){
        return failures>=3&&elapsed>=30000;
    }
    private void listen(){
        while(!closing){
            try{
                snapshot=false;
                client.stream(epoch,cursor,this::accept);
                return;
            }catch(AdminClient.WatchDenied e){
                main.post(()->{
                    if(closing)return;
                    post(AVAILABILITY,HEALTH,"Monitoring stopped","Check phone access and sign in again.");
                    finishMonitor(false);
                });
                return;
            }catch(Exception e){
                if(closing)return;
                long now=SystemClock.elapsedRealtime();
                if(!phoneOnline()){
                    retries=0;firstFailure=0;
                    main.post(()->post(ONGOING,STATUS,"Monitoring interrupted","Waiting for phone connectivity"));
                }else{
                    if(retries++==0)firstFailure=now;
                    if(reportOutage(retries,now-firstFailure)){
                        boolean alert=!offline;
                        offline=true;
                        long checked=System.currentTimeMillis();
                        main.post(()->{
                            if(closing)return;
                            status("offline",0,0,checked,"Server unreachable","Retrying the encrypted connection");
                            if(alert)health("Server unreachable","Your phone has internet, but the server isn’t responding. Retrying…");
                        });
                    }else main.post(()->post(ONGOING,STATUS,"Reconnecting…","Retrying the encrypted connection"));
                }
                try{Thread.sleep(retries==0?15000:Math.min(20000,3000L<<Math.min(3,retries-1)));}
                catch(InterruptedException stopped){return;}
            }
        }
    }
    private void health(String title,String text){
        if(prefs(this).getBoolean(HEALTH,true))post(AVAILABILITY,HEALTH,title,text);
    }
    private void accept(JSONObject event){
        if(closing)return;
        String next=event.optString("epoch"), kind=event.optString("kind");
        long id=event.optLong("id");
        if(next.equals(epoch)&&id<=cursor&&!"status".equals(kind))return;
        cursor=id;epoch=next;retries=0;firstFailure=0;
        if("status".equals(kind))snapshot=true;
        boolean current=snapshot,recovered=current&&offline;
        if(current)offline=false;
        long at=System.currentTimeMillis();
        main.post(()->{
            if(closing)return;
            boolean live=event.optBoolean("live");
            int players=event.optInt("players"),rooms=event.optInt("rooms"),count=event.optInt("count");
            if(current)status(live?"online":"paused",rooms,players,at,live?"Server online":"Hosting paused",
                rooms+(rooms==1?" room":" rooms")+"  ·  "+players+" relaying");
            if(recovered)health("Server reachable again",live?"Hosting is online.":"Hosting is paused.");
            else if(current&&"paused".equals(kind))health("Hosting paused","Players can’t join. The server is reachable.");
            else if(current&&"started".equals(kind))health("Hosting started","Players can join again.");
            if(!prefs(this).getBoolean(PLAYERS,true)||count<=0)return;
            if("joined".equals(kind))arrivals+=count;
            else if("left".equals(kind))departures+=count;
            else if("direct".equals(kind))direct+=count;
            else return;
            if(!batching){batching=true;main.postDelayed(this::sendPlayers,900);}
        });
    }
    private void sendPlayers(){
        batching=false;
        java.util.ArrayList<String> parts=new java.util.ArrayList<>();
        if(arrivals>0)parts.add(arrivals+" connected");
        if(departures>0)parts.add(departures+" disconnected");
        if(direct>0)parts.add(direct+" switched to direct play");
        arrivals=departures=direct=0;
        if(prefs(this).getBoolean(PLAYERS,true))
            post(EVENTS,PLAYERS,"Player activity",String.join("  ·  ",parts));
    }
}

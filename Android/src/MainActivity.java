package net.relayhub.admin;

import android.app.AlertDialog;

import android.graphics.Color;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.os.Bundle;
import android.text.TextUtils;
import android.view.*;
import android.widget.*;
import org.json.JSONArray;
import org.json.JSONObject;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.util.Locale;

public final class MainActivity extends AdminViews {
    private static final int ROOMS = 0, PLAYERS = 1, BANS = 2, STATS = 3;
    private static final String[] TABS = {"Rooms","Players","Bans","Stats"};
    private static final String[] PERIODS = {"Daily","Weekly","Monthly","Uptime"};
    private static final String[] SERIES = {"daily","weekly","monthly","sessions"};
    private AdminSession session;
    private BiometricLogin bio;
    private CheckBox enroll;
    private String pendingPassword;
    private boolean active;
    private FrameLayout root,stage;
    private ServerSummary summaryPanel;
    private String pairing;
    private LinearLayout shell, panes, content, nav, noticeBar, loginBox;
    private ScrollView rail, loginPage;
    private EditText username, password;
    private TextView loginError, loginButton, editAddress, status, host, address, notice, retry;
    private final TextView[] tabs = new TextView[4];
    private final Symbol[] symbols = new Symbol[4];
    private ListView feed;
    private final Feed adapter = new Feed();
    private final int[] positions = new int[9], offsets = new int[9];
    private final String[] selected = new String[9];
    private int tab, period, railY;
    private boolean wide, ready, signedIn, activityLog, securityLog;
    private JSONObject stats, admin, history;
    private JSONArray rooms, players, bans, rows;
    private LinearLayout summary;
    private TextView emergency,protectionButton;
    private View connectionIcon;
    private TextView live, time, count, latency, peak, quality, network, toggle, details;
    private AlertDialog popup, passwordDialog;
    private TextView speed;
    private View graph;
    private TextView diagnosticsButton,gamesButton;
    private DiagnosticsViews diagnostics;

    @Override protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        bio=new BiometricLogin(this);
        positions[0] = -1;
        requestWindowFeature(Window.FEATURE_NO_TITLE);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_SECURE);
        session = (AdminSession)getLastNonConfigurationInstance();
        if (session == null) session = new AdminSession(this);
        if (saved != null) {
            session.username = saved.getString("username",session.username);
            activityLog = saved.getBoolean("activityLog");
            securityLog = saved.getBoolean("securityLog");
            tab = saved.getInt("tab");
            period = saved.getInt("period");
            railY = saved.getInt("rail");
            for (int n = 0; n < positions.length; n++) {
                positions[n] = saved.getInt("pos"+n);
                offsets[n] = saved.getInt("off"+n);
                selected[n] = saved.getString("sel"+n);
            }
        }
        root = new FrameLayout(this);
        root.setBackgroundColor(BG);
        if(saved==null)receivePair(getIntent());
        edgeToEdge(root);
        setContentView(root);
        root.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob) -> {
            int w = r-l-v.getPaddingLeft()-v.getPaddingRight();
            if (w > 0 && (w >= dp(600)) != wide) v.post(this::resize);
            else if (w > 0 && r-l != or-ol && signedIn) v.post(() -> {
                if (feed != null && !isDestroyed()) {
                    if (wide && rail != null) {
                        rail.getLayoutParams().width = Math.min(dp(360),Math.round(available()*.46f));
                        rail.requestLayout();
                    }
                    adapter.notifyDataSetChanged();
                }
            });
        });
    }
    @Override public Object onRetainNonConfigurationInstance() { return session; }
    @Override protected void onStart() { super.onStart(); active=true;session.attach(this); }
    @Override protected void onPostResume() {
        super.onPostResume();
        if(pairing!=null){reviewIncoming();return;}
        if (!session.autoUnlockPending) return;
        session.autoUnlockPending=false;
        if (!signedIn && bio.enabled() && bio.available()) unlockLogin();
    }
    private void unlockLogin() {
        if (active && !isFinishing() && !isDestroyed() && !session.authenticated
                && !session.updating && !bio.busy()) bio.unlock(session::login,this::toast);
    }
    @Override protected void onStop() {
        if (!isChangingConfigurations() || (!signedIn && bio.busy())) session.autoUnlockPending=true;
        active=false;pendingPassword=null;bio.cancel();
        if (password != null) password.setText("");
        if (passwordDialog != null) passwordDialog.dismiss();
        session.detach(false);
        super.onStop();
    }
    @Override protected void onDestroy() {
        if (popup != null) popup.dismiss();
        if (!isChangingConfigurations()) session.detach(true);
        super.onDestroy();
    }
    @Override protected void onSaveInstanceState(Bundle b) {
        remember();
        if (username != null) b.putString("username",username.getText().toString());
        b.putBoolean("activityLog",activityLog);
        b.putBoolean("securityLog",securityLog);
        b.putInt("tab",tab);
        b.putInt("period",period);
        b.putInt("rail",railY);
        for (int i = 0; i < positions.length; i++) {
            b.putInt("pos"+i,positions[i]);
            b.putInt("off"+i,offsets[i]);
            b.putString("sel"+i,selected[i]);
        }
        super.onSaveInstanceState(b);
    }

    private boolean logPage() { return tab == ROOMS && activityLog || tab == BANS && securityLog; }
    private int page() {
        if (logPage()) return tab == ROOMS ? 7 : 8;
        return tab == STATS ? STATS + period : tab;
    }
    private void switchLog() {
        remember();
        if (tab == ROOMS) activityLog = !activityLog;
        if (tab == BANS) securityLog = !securityLog;
        bind();
        restore();
    }
    private void remember() {
        if (feed == null || !ready || feed.getChildCount() == 0) return;
        int first = feed.getFirstVisiblePosition();
        // The narrow overview is the only extra item above the rooms list.
        positions[page()] = first - (tab == ROOMS && !wide ? 1 : 0);
        offsets[page()] = feed.getChildAt(0).getTop();
        if (wide) railY = rail.getScrollY();
    }
    private void restore() {
        int at = positions[page()];
        if (at == -1 && wide && tab == ROOMS) railY = Math.max(0,-offsets[page()]);
        int offset = at == -1 && wide ? 0 : offsets[page()];
        if (!wide && tab == ROOMS) at++;
        feed.setSelectionFromTop(Math.max(0,Math.min(adapter.getCount()-1,at)),offset);
        if (wide) rail.post(() -> { if (wide && rail != null) rail.scrollTo(0,railY); });
    }
    private int available() {
        int width = root.getWidth()-root.getPaddingLeft()-root.getPaddingRight();
        return width > 0 ? width : dp(getResources().getConfiguration().screenWidthDp);
    }
    private void resize() {
        boolean target = available() >= dp(600);
        if (wide == target || isDestroyed()) return;
        remember();
        // Folding at the top of Rooms should land on the overview, not skip it.
        if(!target && tab==ROOMS && positions[page()]==0 && offsets[page()]==0){
            positions[page()]=-1;
            offsets[page()]=-railY;
        }
        wide = target;
        if (feed != null && signedIn) {
            arrange();
            adapter.notifyDataSetChanged();
            restore();
        }
    }
    private void navigate(int index, int bucket) {
        remember();
        tab = index;
        period = bucket;
        bind();
        restore();
    }

    void render() {
        if (isDestroyed() || isFinishing()) return;
        if(!session.updating&&pendingPassword!=null){
            String secret=pendingPassword;
            pendingPassword=null;
            if(session.authenticated)bio.save(session.username,secret,()->toast("Biometric sign-in enabled"),this::toast);
        }
        if(session.settingsSaved&&session.settingsNotice!=null&&!session.authenticated&&bio.enabled())bio.clear();
        if (!session.message.isEmpty()) {
            Toast.makeText(this,session.message,Toast.LENGTH_SHORT).show();
            session.message = "";
        }
        if (root.getChildCount() == 0 || signedIn != session.authenticated) {
            closeDiagnostics();
            if (popup != null) popup.dismiss();
            if (feed != null) feed.setAdapter(null);
            root.removeAllViews();
            stage=root;
            summaryPanel=null;
            signedIn = session.authenticated;
            wide = available() >= dp(600);
            ready = false;
            if (signedIn) {
                username = password = null;
                enroll=null;
                loginBox = null;
                loginError = loginButton = editAddress = null;
                loginPage = null;
                dashboard();
            } else {
                feed = null;
                if (popup != null) popup = null;
                stats = admin = history = null;
                rooms = players = bans = rows = null;
                shell = panes = content = nav = noticeBar = summary = null;
                rail = null;
                speed = null;
                diagnosticsButton = gamesButton = null;
                graph = null;
                live = time = count = latency = peak = quality = network = toggle = details = null;
                status = address = notice = retry = emergency = protectionButton = null;
                connectionIcon = null;
                java.util.Arrays.fill(tabs,null);
                java.util.Arrays.fill(symbols,null);
                activityLog = securityLog = false;
                tab = period = railY = 0;
                java.util.Arrays.fill(positions,0);
                positions[0] = -1;
                java.util.Arrays.fill(offsets,0);
                java.util.Arrays.fill(selected,null);
                loginPage();
            }
        }
        if (session.settingsNotice != null) {
            LinearLayout result = dialog(session.settingsSaved ? "Settings saved" : "Couldn’t confirm the change");
            add(result,note(session.settingsNotice),12);
            session.settingsNotice = null;
            show(result,"Done");
        }
        if (!signedIn) {
            loginError.setText(session.updating ? "Please wait…" : session.problem);
            loginError.setTextColor(session.updating ? BLUE : PINK);
            loginError.setVisibility(loginError.length() == 0 ? View.GONE : View.VISIBLE);
            enable(loginButton,!session.updating);
            enable(username,!session.updating);
            enable(password,!session.updating);
            enable(editAddress,!session.updating);
            editAddress.setText(session.host.isEmpty()?"Add server":"Servers");
            host.setText(session.host.isEmpty()?"Add a server to sign in.":session.host);
            return;
        }
        boolean first = !ready && session.state != null;
        ready = session.state != null;
        bind();
        if (first) {
            restore();
        }
    }

    private void loginPage() {
        loginBox = column();
        pad(loginBox,16,18);
        loginBox.setGravity(Gravity.CENTER_HORIZONTAL);
        loginBox.addView(new Symbol(4,MINT),dp(50),dp(50));
        TextView title = add(loginBox,label("RelayHub",26,WHITE,true),10);
        title.setGravity(Gravity.CENTER);
        TextView sub = add(loginBox,label("Server administration",16,BLUE,true),5);
        sub.setGravity(Gravity.CENTER);
        LinearLayout card = add(loginBox,column(),18);
        panel(card,false);
        add(card,label("Sign in",22,WHITE,true),0);
        host = add(card,note(session.host),7);
        editAddress=add(card,action("Servers",BLUE,this::settings),8);
        if(bio.enabled()){
            add(card,action("Use fingerprint or face",MINT,this::unlockLogin),12);
            add(card,action("Remove biometric sign-in",BLUE,this::removeBiometrics),6);
        }
        add(card,note("Use the username and password you set in the Windows server app under Settings."),10);
        TextView nameLabel = add(card,label("Username",14,WHITE,true),16);
        username = add(card,input("Username",false,256),6);
        username.setId(View.generateViewId());
        nameLabel.setLabelFor(username.getId());
        username.setText(session.username);
        username.setSelection(username.length());
        username.setImeOptions(android.view.inputmethod.EditorInfo.IME_ACTION_NEXT |
            android.view.inputmethod.EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING);
        TextView passLabel = add(card,label("Password",14,WHITE,true),14);
        password = add(card,input("Password",true,1024),6);
        password.setId(View.generateViewId());
        passLabel.setLabelFor(password.getId());
        username.setNextFocusForwardId(password.getId());
        password.setImeOptions(android.view.inputmethod.EditorInfo.IME_ACTION_DONE |
            android.view.inputmethod.EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING);
        password.setOnEditorActionListener((v,action,event) -> {
            if (action != android.view.inputmethod.EditorInfo.IME_ACTION_DONE) return false;
            login();
            return true;
        });
        loginError = add(card,note(""),12);
        loginError.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        if(!bio.enabled()&&bio.available()){
            enroll=check(card,"Enable biometric sign-in",false);
            add(card,note("Confirm with a fingerprint or supported face to save this login encrypted on this phone."),4);
        }
        loginButton = add(card,action("Sign in",MINT,this::login),14);

        add(loginBox,note("Admin controls lock after a minute in the background. Live monitoring stays on until you stop it."),14);
        FrameLayout wrapper = new FrameLayout(this) {
            @Override protected void onMeasure(int w, int h) {
                int width = Math.min(MeasureSpec.getSize(w),dp(480));
                super.onMeasure(MeasureSpec.makeMeasureSpec(width,MeasureSpec.EXACTLY),h);
            }
        };
        wrapper.addView(loginBox,new FrameLayout.LayoutParams(FILL,WRAP,Gravity.CENTER));
        loginPage = scroll(wrapper);
        ((FrameLayout.LayoutParams)wrapper.getLayoutParams()).gravity = Gravity.CENTER_HORIZONTAL;
        loginPage.setFillViewport(true);
        stage.addView(loginPage);
    }

    private void login() {
        if (session.updating || session.authenticated || bio.busy()) return;
        String name = username.getText().toString().trim();
        if (!name.matches("[A-Za-z0-9._-]{1,32}")) {
            username.requestFocus();
            username.setError(name.isEmpty() ? "Enter your username." :
                "Use 1–32 letters (A–Z), digits, periods, dashes or underscores. Capitalization doesn’t matter.");
            return;
        }
        String value = password.getText().toString();
        if (value.isEmpty()) { password.requestFocus(); password.setError("Enter your password."); return; }
        if(session.host.isEmpty()){settings();return;}
        username.setText(name);
        username.setSelection(name.length());
        password.setText("");
        android.view.inputmethod.InputMethodManager ime =
            (android.view.inputmethod.InputMethodManager)getSystemService(INPUT_METHOD_SERVICE);
        ime.hideSoftInputFromWindow(password.getWindowToken(),0);
        pendingPassword=enroll!=null&&enroll.isChecked()?value:null;
        session.login(name,value);
    }

    private void toast(String message){Toast.makeText(this,message,Toast.LENGTH_LONG).show();}
    private void removeBiometrics(){
        if(session.updating)return;
        if(popup!=null)popup.dismiss();
        toast(bio.clear()?"Biometric sign-in removed":"Couldn’t confirm removal");
        if(!signedIn){
            root.removeAllViews();
            render();
        }
    }
    private CheckBox check(LinearLayout box,String text,boolean checked){
        CheckBox c=add(box,new CheckBox(this),8);
        c.setText(text);c.setTextSize(15);c.setTextColor(WHITE);
        c.setButtonTintList(android.content.res.ColorStateList.valueOf(MINT));
        c.setMinHeight(dp(48));c.setChecked(checked);
        return c;
    }
    private void monitorSettings(){
        LinearLayout box=dialog("Alerts & widget");
        android.content.SharedPreferences p=LiveMonitor.prefs(this);
        boolean running=LiveMonitor.running;
        add(box,label(running?"Monitoring on":"Monitoring off",16,running?MINT:GREY,true),10);
        add(box,note("Live updates use a background connection and may increase battery use. Monitoring continues after sign-out without admin access."),10);
        CheckBox players=check(box,"Player connections and departures",p.getBoolean(LiveMonitor.PLAYERS,true));
        CheckBox health=check(box,"Outages, recovery and hosting changes",p.getBoolean(LiveMonitor.HEALTH,true));
        CheckBox attacks=check(box,"Suspected attack alerts",p.getBoolean(LiveMonitor.ATTACK,true));
        add(box,note("Get warnings for suspicious bursts, temporary bans and critical activity. Set automatic lockdown in Server protection."),3);
        add(box,action(running?"Save alert choices":"Start monitoring",MINT,()->{
            p.edit().putBoolean(LiveMonitor.PLAYERS,players.isChecked())
                .putBoolean(LiveMonitor.HEALTH,health.isChecked())
                .putBoolean(LiveMonitor.ATTACK,attacks.isChecked()).apply();
            popup.dismiss();
            if(running){toast("Alert choices saved");return;}
            if(android.os.Build.VERSION.SDK_INT>=33&&checkSelfPermission("android.permission.POST_NOTIFICATIONS")!=0)
                requestPermissions(new String[]{"android.permission.POST_NOTIFICATIONS"},42);
            else requestMonitoring();
        }),12);
        if(running)add(box,action("Stop monitoring",PINK,()->{
            popup.dismiss();LiveMonitor.stop(this);
        }),8);
        else if(p.getBoolean("pendingStop",false))add(box,action("Retry removing monitor access",PINK,()->{
            popup.dismiss();LiveMonitor.disable(this,new AdminClient(getApplicationContext()));
        }),8);
        add(box,action("Android notification settings",BLUE,()->startActivity(
            new android.content.Intent(android.provider.Settings.ACTION_APP_NOTIFICATION_SETTINGS)
                .putExtra(android.provider.Settings.EXTRA_APP_PACKAGE,getPackageName()))),8);
        add(box,label("Home screen widget",16,WHITE,true),18);
        add(box,note("Touch and hold your home screen, open Widgets and choose RelayHub. Turn on monitoring for live counts while the app is closed."),6);
        if(bio.enabled())add(box,action("Remove biometric sign-in",BLUE,this::removeBiometrics),16);
        show(box,"Done");
    }
    @Override public void onRequestPermissionsResult(int request,String[] permissions,int[] grants){
        super.onRequestPermissionsResult(request,permissions,grants);
        if(request==42)requestMonitoring();
    }
    private void requestMonitoring(){
        if(!getSystemService(android.app.NotificationManager.class).areNotificationsEnabled()){
            toast("Allow RelayHub notifications in Android settings to start monitoring.");return;
        }
        if(!active||!signedIn||session.updating){toast("Return to the dashboard and try again.");return;}
        session.startMonitor();
    }
    boolean beginMonitoring(){
        if(!active||isFinishing()||isDestroyed())return false;
        try{
            LiveMonitor.prefs(this).edit().putBoolean("enabled",true).apply();
            startForegroundService(new android.content.Intent(this,LiveMonitor.class));
            toast("Monitoring started");
            return true;
        }catch(RuntimeException failure){
            LiveMonitor.prefs(this).edit().putBoolean("enabled",false).apply();
            toast("Android couldn’t start monitoring. Try again while the app is open.");
            return false;
        }
    }

    private void dashboard() {
        shell = column();
        stage.addView(shell);
        LinearLayout header = add(shell,row(),0);
        pad(header,12,7);
        connectionIcon=new Symbol(4,MINT);
        header.addView(connectionIcon,dp(32),dp(32));
        LinearLayout title = stretch(header,column(),6);
        status = add(title,line("",17,WHITE),0);
        host = add(title,line("",13,GREY),3);
        status.setAutoSizeTextTypeUniformWithConfiguration(11,17,1,android.util.TypedValue.COMPLEX_UNIT_SP);
        host.setAutoSizeTextTypeUniformWithConfiguration(10,13,1,android.util.TypedValue.COMPLEX_UNIT_SP);
        emergency=add(header,action("Lockdown",PINK,this::emergencyAction),0);
        emergency.setMinWidth(dp(94));
        pad(emergency,10,8);
        emergency.setFilterTouchesWhenObscured(true);
        ((LinearLayout.LayoutParams)emergency.getLayoutParams()).setMarginEnd(dp(7));
        address = add(header,action("Log out",BLUE,() -> session.logout(false)),0);
        pad(address,9,8);
        noticeBar = add(shell,row(),0);
        noticeBar.setBackgroundColor(BUTTON);
        pad(noticeBar,12,4);
        notice = stretch(noticeBar,note(""),0);
        notice.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        notice.setMaxLines(3);
        notice.setEllipsize(TextUtils.TruncateAt.END);
        retry = add(noticeBar,action("Retry",BLUE,session::poll),0);
        panes = row();
        shell.addView(panes,new LinearLayout.LayoutParams(FILL,0,1));
        content = column();
        feed = new ListView(this);
        feed.setDivider(null);
        feed.setSelector(new android.graphics.drawable.ColorDrawable(Color.TRANSPARENT));
        feed.setVerticalScrollBarEnabled(false);
        feed.setItemsCanFocus(true);
        feed.setCacheColorHint(Color.TRANSPARENT);
        feed.setAdapter(adapter);
        feed.setSaveEnabled(false);
        content.addView(feed,new LinearLayout.LayoutParams(FILL,0,1));
        nav = add(content,row(),0);
        nav.setBackgroundColor(CARD);
        pad(nav,4,5);
        for (int i = 0; i < 4; i++) {
            final int index = i;
            LinearLayout item = stretch(nav,column(),0);
            item.setGravity(Gravity.CENTER);
            item.setFocusable(true);
            item.setOnClickListener(v -> navigate(index,period));
            pad(item,0,6);
            item.addView(symbols[i] = new Symbol(i,GREY),dp(22),dp(22));
            tabs[i] = add(item,line(TABS[i],12,GREY),3);
            tabs[i].setGravity(Gravity.CENTER);
            tabs[i].setAutoSizeTextTypeUniformWithConfiguration(10,13,1,android.util.TypedValue.COMPLEX_UNIT_SP);
            item.setContentDescription(TABS[i]);
        }
        overview();
        arrange();
    }

    private void arrange() {
        panes.removeAllViews();
        if (summary.getParent() instanceof ViewGroup)
            ((ViewGroup)summary.getParent()).removeView(summary);
        // The adapter owns the narrow summary, the left scroll pane owns the wide one.
        feed.setAdapter(null);
        if (wide) {
            rail = scroll(summary);
            pad(rail,0,0);
            panes.addView(rail,new LinearLayout.LayoutParams(Math.min(dp(360),Math.round(available()*.46f)),FILL));
        }
        panes.addView(content,new LinearLayout.LayoutParams(0,FILL,1));
        feed.setAdapter(adapter);
    }

    private TextView metric(LinearLayout row,String label,int gap) {
        LinearLayout cell = stretch(row,column(),gap);
        add(cell,note(label),0);
        return add(cell,label("—",21,WHITE,true),4);
    }
    private void overview() {
        summary = column();
        summary.setPadding(dp(12),dp(10),dp(12),dp(4));
        {
            LinearLayout row=add(summary,row(),0);
            LinearLayout heading=stretch(row,column(),0);
            live=add(heading,label("Server",17,MINT,true),0);
            time=add(heading,note(""),3);
            toggle=add(row,action("",MINT,this::toggleHosting),0);
            summaryPanel=new ServerSummary(this);
            add(summary,summaryPanel,9);
        }
        LinearLayout card = add(summary,column(),10);
        panel(card,false);
        LinearLayout metrics = add(card,row(),0);
        count = metric(metrics,"Relay players",0);
        peak = metric(metrics,"Peak today",8);
        metrics = add(card,row(),15);
        metrics.setVisibility(View.GONE);
        latency = metric(metrics,"Avg. ping",0);
        quality = metric(metrics,"Quality",8);
        LinearLayout throughput = add(card,row(),15);
        speed = stretch(throughput,label("",14,BLUE,true),0);
        graph = new View(this) {
            final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
            @Override protected void onDraw(Canvas canvas) {
                float[] rates = session.rate;
                int first = rates.length-session.sampleCount;
                float max = 1;
                for (int i=first;i<rates.length;i++) max = Math.max(max,rates[i]);
                int base = getHeight()-dp(3);
                float step = (getWidth()-dp(6))/(float)(rates.length-1);
                paint.setStrokeWidth(dp(1));
                paint.setColor(EDGE);
                canvas.drawLine(0,base,getWidth(),base,paint);
                paint.setStrokeWidth(dp(2));
                paint.setStrokeCap(Paint.Cap.ROUND);
                paint.setColor(MINT);
                float prev = base;
                for (int i=first;i<rates.length;i++) {
                    float x = dp(3)+i*step;
                    float y = base-(base-dp(3))*rates[i]/max;
                    if (i>first) canvas.drawLine(x-step,prev,x,y,paint);
                    if (i==rates.length-1) canvas.drawCircle(x,y,dp(2),paint);
                    prev = y;
                }
            }
        };
        graph.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        throughput.addView(graph,dp(88),dp(30));
        network = add(card,note(""),8);
        diagnosticsButton = add(card,action("Diagnostics",BLUE,this::openDiagnostics),12);
        gamesButton = add(card,action("Manage games",BLUE,this::manageGames),8);
        details = add(card,action("Server details",BLUE,this::serverDetails),8);
        protectionButton=add(card,action("Server protection",BLUE,this::protection),8);
        add(card,action("Alerts & widget",BLUE,this::monitorSettings),8);
    }

    private static JSONObject object(JSONObject obj,String key) {
        JSONObject o = obj == null ? null : obj.optJSONObject(key);
        return o == null ? new JSONObject() : o;
    }
    private static JSONArray array(JSONObject obj,String key) {
        JSONArray a = obj == null ? null : obj.optJSONArray(key);
        return a == null ? new JSONArray() : a;
    }

    private void bind() {
        stats = object(session.state,"stats");
        admin = object(stats,"admin");
        history = object(admin,"history");
        rooms = array(stats,"rooms");
        players = array(admin,"players");
        bans = array(admin,"bans");
        rows = logPage() ? (tab == ROOMS ? array(stats,"events") : array(admin,"alerts")) :
            tab == ROOMS ? rooms : tab == PLAYERS ? players :
            tab == BANS ? bans : array(history,SERIES[period]);
        boolean supported=ready && session.state.opt("lockdown") instanceof Boolean;
        boolean locked=supported && session.state.optBoolean("lockdown");
        boolean ok = session.current(), running = ready && !locked && session.state.optBoolean("live");
        connectionIcon.setVisibility(supported ? View.GONE : View.VISIBLE);
        emergency.setVisibility(supported ? View.VISIBLE : View.GONE);
        emergency.setText(locked ? "Restore" : "Lockdown");
        emergency.setContentDescription(locked ? "Restore multiplayer hosting" : "Emergency lockdown");
        if(locked)tint(emergency,MINT);
        else {
            emergency.setBackground(surface(0xffb32638,12,0));
            emergency.setTextColor(WHITE);
        }
        enable(emergency,supported && ok);
        protectionButton.setVisibility(supported && Protection.version(session.state)!=null?View.VISIBLE:View.GONE);
        enable(protectionButton,ok);
        status.setText(session.updating ? "Updating…" : !session.problem.isEmpty() ? "Disconnected" :
            !ok ? "Connecting…" : locked ? "Locked down" : running ? "Server online" : "Server stopped");
        status.setTextColor(ok ? locked ? PINK : running ? MINT : GOLD : GREY);
        host.setText(session.host);
        enable(address,true);
        noticeBar.setVisibility(session.problem.isEmpty() ? View.GONE : View.VISIBLE);
        notice.setText((ready ? "Last known data. " : "") + session.problem);
        notice.setTextColor(PINK);

        for (int i=0;i<4;i++) {
            boolean active = i == tab;
            View item = nav.getChildAt(i);
            item.setSelected(active);
            item.setBackground(active ? surface(DARK_MINT,12,0) : null);
            symbols[i].color(active ? ACCENT : GREY);
            tabs[i].setTextColor(active ? ACCENT : GREY);
        }

        int playing = 0, samples = 0;
        double total = 0;
        for (int i = 0; i < players.length(); i++) {
            JSONObject p = players.optJSONObject(i);
            if (p == null || !"Relaying".equals(p.optString("state"))) continue;
            playing++;
            if (!p.isNull("ping")) { total += p.optDouble("ping",0); samples++; }
        }
        double ping = samples == 0 ? -1 : total/samples;
        JSONObject today = array(history,"daily").optJSONObject(0);
        live.setText(!ready ? "Server overview" : locked ? "Lockdown active" : running ? "Hosting" : "Hosting paused");
        live.setTextColor(locked ? PINK : running && ok ? MINT : WHITE);
        time.setText(locked ? (ok ? lockSummary() : "Last known state. Refresh to verify.") : ready ? "Uptime  " + duration(session.state.optLong("uptime")/1000)
            + "   ·   " + size(stats.optLong("bytes")) : "Waiting for status…");
        count.setText(ready ? String.valueOf(playing) : "—");
        peak.setText(peakOf(today));
        latency.setText(pingText(ping));
        quality.setText(qualityOf(ping));
        quality.setTextColor(pingColor(ping));
        speed.setText(session.sampleCount == 0 ? "Relay rate   —" :
            size(Math.round((double)session.rate[session.rate.length-1]))+"/s");
        speed.setContentDescription("Relay data rate "+speed.getText());
        graph.invalidate();
        network.setText(!ready || session.state.isNull("network") ? "" : session.state.optString("network"));
        network.setVisibility(network.length() > 0 ? View.VISIBLE : View.GONE);
        toggle.setText(running ? "Stop server" : "Start server");
        tint(toggle,running ? PINK : MINT);
        if(summaryPanel!=null && running && !supported){toggle.setBackground(surface(0xffab2635,12,0));toggle.setTextColor(WHITE);}
        toggle.setVisibility(locked ? View.GONE : View.VISIBLE);
        enable(toggle,ok && !locked);
        enable(details,ready);
        gamesButton.setVisibility(stats.optJSONArray("gamePolicies")==null?View.GONE:View.VISIBLE);
        enable(gamesButton,ok);
        JSONObject health = stats.optJSONObject("health");
        if(summaryPanel!=null)summaryPanel.update(health,ready?players.length():-1,ok&&running?ping:-1);
        int score = health == null ? -1 : health.optInt("score",-1);
        diagnosticsButton.setText(score < 0 ? "Diagnostics" : "Diagnostics   ·   "+score+"/100");
        diagnosticsButton.setTextColor(!ok || score < 0 ? BLUE : DiagnosticsViews.scoreColor(score));
        enable(diagnosticsButton,ready);
        if (diagnostics != null) diagnostics.update(health,ok,running);
        adapter.notifyDataSetChanged();
    }

    boolean diagnosticsVisible(){return diagnostics!=null;}
    private void openDiagnostics() {
        if (!ready || diagnostics != null) return;
        diagnostics = new DiagnosticsViews(this,this::closeDiagnostics);
        shell.setVisibility(View.GONE);
        stage.addView(diagnostics,new FrameLayout.LayoutParams(FILL,FILL));
        diagnostics.update(stats.optJSONObject("health"),session.current(),session.state.optBoolean("live"));
        if(session.current())session.poll();
    }

    private void closeDiagnostics() {
        if (diagnostics == null) return;
        stage.removeView(diagnostics);
        diagnostics = null;
        shell.setVisibility(View.VISIBLE);
    }

    @Override public void onBackPressed() {
        if (diagnostics != null) closeDiagnostics();
        else super.onBackPressed();
    }

    private final class Feed extends BaseAdapter {
        private int first() { return tab == ROOMS && !wide ? 1 : 0; }
        @Override public int getCount() { return rows == null ? 0 : first()+1+rows.length(); }
        @Override public Object getItem(int i) { return rows.optJSONObject(i-first()-1); }
        @Override public long getItemId(int i) { return i; }
        @Override public boolean isEnabled(int i) { return false; }
        @Override public boolean areAllItemsEnabled() { return false; }
        @Override public int getItemViewType(int i) { return IGNORE_ITEM_VIEW_TYPE; }
        @Override public View getView(int position,View recycled,ViewGroup parent) {
            if (position < first()) {
                FrameLayout header = new FrameLayout(MainActivity.this);
                if (summary.getParent() != null) ((ViewGroup)summary.getParent()).removeView(summary);
                header.addView(summary,new FrameLayout.LayoutParams(FILL,WRAP));
                return header;
            }
            LinearLayout wrap = column();
            wrap.setPadding(dp(12),dp(5),dp(12),dp(5));
            if (position == first()) heading(wrap);
            else if (logPage()) {
                String event = rows.optString(position-first()-1);
                LinearLayout card = add(wrap,column(),0);
                panel(card,false);
                add(card,label(event,14,tab == BANS ? GOLD : WHITE,false),0);
            }
            else {
                JSONObject data = (JSONObject)getItem(position);
                if (data != null) entry(wrap,data);
            }
            return wrap;
        }
    }

    private void heading(LinearLayout wrap) {
        String title = tab == STATS ? "Statistics" : TABS[tab] + (ready ? "   ·   " + rows.length() : "");
        if (logPage()) title = tab == ROOMS ? "Session activity" : "Security log";
        add(wrap,label(title,21,WHITE,true),8);
        if (tab == ROOMS || tab == BANS) {
            LinearLayout options = add(wrap,row(),12);
            String a = tab == ROOMS ? "Rooms" : "IP bans";
            String b = tab == ROOMS ? "Activity" : "Security log";
            stretch(options,action(a,logPage() ? BLUE : MINT,() -> { if (logPage()) switchLog(); }),0);
            stretch(options,action(b,logPage() ? MINT : BLUE,() -> { if (!logPage()) switchLog(); }),6);
        }
        if(tab==BANS && lockControlReady() && Protection.version(session.state)!=null)
            add(wrap,action("Server protection",BLUE,this::protection),10);
        if (tab == STATS) {
            LinearLayout controls = null;
            int paneWidth = available() - (wide ? rail.getLayoutParams().width : 0);
            boolean compact = paneWidth < dp(390)*getResources().getConfiguration().fontScale;
            for (int i = 0; i < PERIODS.length; i++) {
                final int chosen = i;
                if (i == 0 || (i == 2 && compact)) controls = add(wrap,row(),i==0?12:6);
                TextView b = action(PERIODS[i],period == i ? MINT : BLUE,() -> navigate(STATS,chosen));
                pad(b,4,7);
                stretch(controls,b,controls.getChildCount() == 0 ? 0 : 5);
            }
            String hint = period == 3 ? "Listening sessions in your phone’s time zone." :
                "Server calendar" + (period == 1 ? " · Weeks start Monday" : "") +
                ". Direct games are host reports. Peaks count simultaneous relay players.";
            add(wrap,note(hint),10);
            if (!history.isNull("warning")) add(wrap,label(history.optString("warning"),14,GOLD,false),6);
        } else if (tab == BANS && !logPage()) {
            TextView b = add(wrap,action("Ban an IP address",BLUE,() -> ban(null)),10);
            enable(b,session.current());
        } else if (tab == PLAYERS && rows.length() > 0) {
            add(wrap,note("Includes listings and reservations. Ping measures the connection to the server."),8);
        }
        if (rows.length() == 0) {
            String titleText = !ready ? "Waiting for server data" : logPage() ? "No recent events" : new String[]{
                "No open rooms","No players listed","No active bans","No history yet"}[tab];
            LinearLayout card = add(wrap,column(),12);
            panel(card,false);
            add(card,label(titleText,17,WHITE,true),0);
            if (ready && tab == ROOMS && !logPage()) add(card,note(session.state.optBoolean("live") ?
                "Rooms appear here when a player hosts a game." : "Start the server to accept rooms."),6);
        }
    }

    static String closeCommand(String id,boolean room){
        if(id==null||!id.matches(room?"(?:[0-9a-f]{12}|[0-9a-fA-F]{32})":"[0-9a-fA-F]{32}"))return null;
        return (room?"kick ":"player ")+id;
    }

    private String key(JSONObject row) {
        return row.optString(tab == BANS ? "ip" : tab == STATS ? "start" : "id");
    }

    private void roomFields(LinearLayout card,JSONObject room) {
        JSONObject fields = room.optJSONObject("fields");
        if (fields == null || fields.length() == 0 || fields.length() > 4 ||
                room.optString("mode").startsWith("Private")) return;
        // Keep game-defined keys literal and stable across dashboard refreshes.
        java.util.TreeMap<String,Integer> values = new java.util.TreeMap<>();
        java.util.Iterator<String> keys = fields.keys();
        while (keys.hasNext()) {
            String key = keys.next();
            Object value = fields.opt(key);
            if (!key.matches("[a-z][a-z0-9_]{0,11}") || !(value instanceof Integer)) return;
            values.put(key,(Integer)value);
        }
        LinearLayout box = add(card,column(),12);
        box.setBackground(surface(BG,10,EDGE));
        pad(box,12,10);
        add(box,label("Game details",14,BLUE,true),0);
        for (String key : values.keySet()) {
            LinearLayout pair = add(box,row(),7);
            stretch(pair,label(key,14,GREY,false),0);
            TextView value = stretch(pair,label(String.valueOf(values.get(key)),14,WHITE,true),6);
            value.setGravity(Gravity.END);
        }
    }

    private void entry(LinearLayout wrap,JSONObject data) {
        String key = key(data);
        int pageId = page();
        boolean active = key.equals(selected[pageId]);
        LinearLayout card = add(wrap,column(),0);
        panel(card,active);
        if (tab == STATS) {
            if (period == 3) sessionCard(card,data);
            else statistics(card,data);
            return;
        }
        card.setFocusable(true);
        card.setOnClickListener(v -> {
            if (pageId != page()) return;
            selected[pageId] = active ? null : key;
            adapter.notifyDataSetChanged();
        });
        card.setSelected(active);
        String ip = data.optString("ip"), state = data.optString("state");
        String title = tab == ROOMS ? data.optString("name") : tab == PLAYERS ?
            data.optString("role")+"   ·   "+ip : ip;
        LinearLayout heading = add(card,row(),0);
        stretch(heading,label(title,17,WHITE,true),0);
        add(heading,label(active ? "−" : "+",21,BLUE,true),0);
        if (tab == BANS) {
            String expiry = data.isNull("until") ? "Permanent" : "Until " + timestamp(data.optString("until"));
            add(card,label(expiry,14,GOLD,false),6);
            if (active) {
                TextView b = add(card,action("Unban",MINT,() ->
                    confirm("Unban "+ip+"?","Everyone sharing this address can connect again.",
                        "Unban",MINT,() -> session.command("unban "+ip,"Ban removed."))),14);
                enable(b,session.current());
            }
            return;
        }
        if (tab == ROOMS) {
            state = data.optString("status");
            add(card,note(data.optString("game")+"   ·   v"+data.optInt("version",1)+"   ·   "+data.optString("mode")),5);
            int color = "Reconnecting".equals(state) ? GOLD :
                    "Relaying".equals(state) || "Direct".equals(state) ? MINT : BLUE;
            add(card,label(state+"   ·   "+data.optInt("players")+" / "+data.optInt("capacity",2),15,color,true),8);
        } else {
            add(card,note(data.optString("room")+"   ·   "+state),5);
            double ping = data.isNull("ping") ? -1 : data.optDouble("ping",-1);
            if (ping >= 0 && !"Reconnecting".equals(state))
                add(card,label(pingText(ping)+"   ·   "+qualityOf(ping),15,pingColor(ping),true),8);
        }
        boolean direct = tab == ROOMS && "Direct".equals(state);
        add(card,note(duration(data.optLong("seconds"))+"   ·   "+
            (direct ? "Reported by host" : size(data.optLong("bytes")))),6);
        if (!active) return;
        String command=closeCommand(key,tab==ROOMS);
        if (tab == ROOMS) {
            if ("Reconnecting".equals(state))
                add(card,note("Player slots are reserved while the game reconnects."),10);
            roomFields(card,data);
            String actionText = direct ? "Remove listing" : "Close room";
            String detail = direct ? "The direct match can continue after it disappears from the room browser." :
                    "Players will lose their relay connection and cannot resume this room.";
            TextView b = add(card,action(actionText,PINK,() ->
                confirm((direct ? "Remove listing for " : "Close ")+title+"?",detail,actionText,PINK,
                    () -> session.command(command,direct ? "Listing removed." : "Room closed."))),14);
            enable(b,session.current()&&command!=null);
        } else {
            LinearLayout actions = add(card,row(),14);
            boolean reserved = "Guest".equals(data.optString("role")) && "Reserved".equals(state);
            TextView kick = stretch(actions,action("Kick",PINK,() -> confirm("Kick "+title+"?",
                "Room: "+data.optString("room")+"\n\n"+(reserved ?
                "This cancels the guest reservation." : "Removing this player may close the room and disconnect other players."),
                "Kick player",PINK,() -> session.command(command,"Player removed."))),0);
            TextView ban = stretch(actions,action("Ban IP",PINK,() -> ban(ip)),8);
            enable(kick,session.current()&&command!=null);
            enable(ban,session.current());
        }
    }

    private void sessionCard(LinearLayout card,JSONObject data) {
        String status = data.optString("status");
        add(card,label(status+"   ·   "+duration(data.optLong("uptimeSeconds")),17,
            status.equals("Running") ? MINT : WHITE,true),0);
        add(card,note("Started "+timestamp(data.optString("start"))),8);
        if (!status.equals("Running"))
            add(card,note((status.equals("Interrupted")?"Last saved ":"Stopped ")+timestamp(data.optString("end"))),4);
    }

    private void statistics(LinearLayout card,JSONObject data) {
        String start = data.optString("start");
        try {
            start = LocalDate.parse(start).format(DateTimeFormatter.ofPattern(period == 2 ? "MMMM yyyy" : "MMM d, yyyy"));
        } catch (RuntimeException ignored) {}
        add(card,label((period == 1 ? "Week of " : "")+start,17,WHITE,true),0);
        add(card,note("Uptime  "+duration(data.optLong("uptimeSeconds"))),5);
        long direct = data.optLong("direct"), relays = data.optLong("relays");
        boolean tracked = data.optBoolean("peakTracked");
        LinearLayout legend = add(card,row(),14);
        stretch(legend,label("Direct  "+(tracked?direct:"—"),15,MINT,true),0);
        stretch(legend,label("Relay  "+(tracked?relays:"—"),15,BLUE,true),8);
        LinearLayout bar = add(card,row(),8);
        bar.setBackground(surface(EDGE,5,0));
        bar.setMinimumHeight(dp(7));
        if (direct+relays > 0) {
            for (int i=0;i<2;i++) {
                long value = i==0?direct:relays;
                if (value <= 0) continue;
                View part = new View(this);
                part.setBackground(surface(i==0?MINT:BLUE,4,0));
                bar.addView(part,new LinearLayout.LayoutParams(0,dp(7),value));
            }
        }
        long samples = data.optLong("pingSamples");
        double mean = samples > 0 ? data.optLong("pingMicros")/(1000d*samples) : -1;
        add(card,label("Avg.  "+pingText(mean)+"   ·   "+qualityOf(mean),15,pingColor(mean),true),12);
        add(card,note("Peak players  "+peakOf(data)+"   ·   "+size(data.optLong("bytes"))),7);
        add(card,note(data.optLong("rooms")+" rooms   ·   "+data.optLong("joins")+" joins"),5);
        if (data.optLong("unconfirmed") > 0) add(card,note(data.optLong("unconfirmed")+" unconfirmed joins"),5);
        if (samples > 0) add(card,note(String.format(Locale.getDefault(),"%.1f%% at 150 ms or higher",
            data.optLong("slowSamples")*100d/samples)),5);
    }

    private static String timestamp(String raw) {
        try {
            return OffsetDateTime.parse(raw).atZoneSameInstant(ZoneId.systemDefault())
                    .format(DateTimeFormatter.ofPattern("MMM d, yyyy  HH:mm"));
        } catch (RuntimeException ignored) { return raw; }
    }
    static String duration(long seconds) {
        if (seconds >= 86400) return seconds/86400+"d "+seconds/3600%24+"h "+seconds/60%60+"m";
        if (seconds >= 3600) return seconds/3600+"h "+seconds/60%60+"m";
        if (seconds >= 60) return seconds/60+"m "+seconds%60+"s";
        return seconds+"s";
    }
    static String size(long bytes) {
        if (bytes < 1024) return bytes+" B";
        double value = bytes;
        String[] units = {"B","KiB","MiB","GiB","TiB","PiB"};
        int i = 0;
        while (value >= 1024 && i < units.length-1) { i++; value /= 1024; }
        return String.format(Locale.getDefault(),"%.1f %s",value,units[i]);
    }
    private static String peakOf(JSONObject data) {
        return data == null || !data.optBoolean("peakTracked") ? "—" : String.valueOf(data.optLong("peak"));
    }
    static String pingText(double ping) {
        return ping < 0 ? "—" : ping < 1 ? "<1 ms" : Math.round(ping)+" ms";
    }
    static String qualityOf(double ping) {
        return ping < 0 ? "No data" : ping < 75 ? "Good" : ping < 150 ? "Fair" : "High";
    }
    static int pingColor(double ping) {
        return ping < 0 ? GREY : ping < 75 ? MINT : ping < 150 ? GOLD : PINK;
    }

    private LinearLayout dialog(String title) {
        if (popup != null) popup.dismiss();
        LinearLayout box = column();
        panel(box,false);
        add(box,label(title,21,WHITE,true),0);
        return box;
    }

    private void show(LinearLayout box) { show(box,"Cancel"); }
    private void show(LinearLayout box,String dismiss) {
        add(box,action(dismiss,WHITE,() -> popup.dismiss()),8);
        popup = new AlertDialog.Builder(this,android.R.style.Theme_Material_Dialog_Alert)
            .setView(scroll(box)).create();
        Window window = popup.getWindow();
        window.setBackgroundDrawable(new android.graphics.drawable.ColorDrawable(Color.TRANSPARENT));
        window.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        window.addFlags(WindowManager.LayoutParams.FLAG_SECURE);
        popup.show();
    }

    private void confirm(String title,String detail,String label,int color,Runnable commit) {
        LinearLayout box = dialog(title);
        add(box,note(detail),13);
        add(box,action(label,color,() -> {
            popup.dismiss();
            commit.run();
        }),20);
        show(box);
    }

    private void receivePair(android.content.Intent intent){
        if(intent!=null&&android.content.Intent.ACTION_VIEW.equals(intent.getAction())){
            pairing=intent.getDataString();
            intent.setData(null);
        }
    }
    @Override protected void onNewIntent(android.content.Intent incoming){
        super.onNewIntent(incoming);
        receivePair(incoming);
        if(active&&pairing!=null)reviewIncoming();
    }
    private void reviewIncoming(){
        String link=pairing; pairing=null;
        session.autoUnlockPending=false;
        if(signedIn||session.updating||bio.busy()){
            toast("Finish signing out before opening a pairing link.");return;
        }
        try{review(Profile.parse(link));}
        catch(IllegalArgumentException bad){toast("Invalid RelayHub pairing link.");}
    }
    private void settings(){
        if(signedIn||session.updating||bio.busy())return;
        LinearLayout box=dialog("Servers");
        for(Profile p:Profile.all(this)){
            add(box,action(p.title()+"  ·  "+p.key.substring(0,8),BLUE,()->review(p)),10);
        }
        add(box,note("Scan the Windows pairing QR with your phone camera and open the link, or paste the link below."),14);
        EditText link=add(box,input("relayhub://pair?…",false,2048),8);
        add(box,action("Review pairing link",MINT,()->{
            try{review(Profile.parse(link.getText().toString()));}
            catch(IllegalArgumentException bad){link.setError("Enter a valid RelayHub pairing link.");}
        }),10);
        add(box,action("Enter manually",BLUE,()->manual(null)),10);
        show(box);
    }
    private void manual(Profile p){
        LinearLayout box=dialog("Server details");
        EditText dns=add(box,input("Host or IP address",false,253),12);
        EditText lan=add(box,input("LAN address (optional)",false,253),8);
        EditText port=add(box,input("Port",false,5),8);
        port.setText(p==null?"41648":String.valueOf(p.port));
        add(box,note("SHA-256 public key fingerprint from Windows"),12);
        EditText pin=add(box,input("64 lowercase hex digits",false,128),6);
        pin.setSingleLine(false);pin.setMaxLines(4);
        if(p!=null){dns.setText(p.host);lan.setText(p.lan);pin.setText(p.key);pin.setEnabled(false);}
        TextView error=add(box,note(""),6);error.setTextColor(PINK);
        add(box,action("Review server",MINT,()->{
            try{review(new Profile(dns.getText().toString(),lan.getText().toString(),port.getText().toString(),pin.getText().toString().trim()));}
            catch(IllegalArgumentException invalid){error.setText("Check the addresses, port (1–65535) and fingerprint.");}
        }),10);
        show(box);
    }
    private void review(Profile p){
        LinearLayout box=dialog("Verify server");
        boolean existing=false;
        for(Profile known:Profile.all(this))if(known.key.equals(p.key))existing=true;
        info(box,"Host",p.title());
        if(!p.lan.isEmpty())info(box,"LAN fallback",p.lan);
        info(box,"SHA-256 public key fingerprint",p.key);
        add(box,note("Compare this entire fingerprint with RelayHub on your PC before entering a password. Saving updates any profile with this key."),12);
        add(box,action("Save and select",MINT,()->changeProfile(p,false)),14);
        add(box,action("Edit address",BLUE,()->manual(p)),8);
        if(existing)add(box,action("Forget server",PINK,()->confirm("Forget server?",p.title(),"Forget",PINK,()->changeProfile(p,true))),8);
        show(box);
    }
    private void changeProfile(Profile p,boolean remove){
        if(signedIn||session.updating||bio.busy())return;
        if(LiveMonitor.running){toast("Stop monitoring from the notification before changing servers.");return;}
        if(popup!=null)popup.dismiss();
        pendingPassword=null;
        session.detach(true);
        if(remove)BiometricLogin.forget(this,p.key);
        p.save(this,remove);
        StatusWidget.update(this,"unknown",0,0,0);
        bio=new BiometricLogin(this);
        session=new AdminSession(this);
        session.autoUnlockPending=false;
        root.removeAllViews();
        session.attach(this);
    }


    private void info(LinearLayout box,String key,String value) {
        add(box,note(key),14);
        add(box,label(value,16,WHITE,true),3);
    }

    // A stored entry overrides the defaults for exactly one game/version pair.
    private static final class GameRule {
        final String game;
        final int version,capacity,rooms,players;
        final boolean hosting,privacy,joins;
        GameRule(String game,int version,int capacity,int rooms,int players,boolean hosting,boolean privacy,boolean joins){
            this.game=game;this.version=version;this.capacity=capacity;this.rooms=rooms;this.players=players;
            this.hosting=hosting;this.privacy=privacy;this.joins=joins;
        }
        GameRule(JSONObject item){
            this(item.optString("game"),item.optInt("version",1),item.optInt("capacity",8),
                item.optInt("maxRooms",0),item.optInt("maxPlayers",0),item.optBoolean("hosting",true),
                item.optBoolean("allowPrivate",true),item.optBoolean("allowJoins",true));
        }
        String key(){return game+" "+version;}
        String title(){return game+"   ·   v"+version;}
        String command(){
            return "game set "+key()+" "+capacity+" "+rooms+" "+players+
                (hosting?" 1":" 0")+(privacy?" 1":" 0")+(joins?" 1":" 0");
        }
        static String limit(int n){return n==0?"unlimited":String.valueOf(n);}
        String summary(){
            return capacity+" per room   ·   Rooms "+limit(rooms)+"   ·   Total players "+limit(players)+
                "\nHosting "+(hosting?"on":"off")+"   ·   Private "+(privacy?"on":"off")+"   ·   Joins "+(joins?"on":"off");
        }
    }
    private java.util.Map<String,GameRule> rules(){
        java.util.Map<String,GameRule> result=new java.util.TreeMap<>();
        JSONArray list=array(stats,"gamePolicies");
        for(int i=0;i<list.length();i++){
            JSONObject entry=list.optJSONObject(i);
            if(entry==null)continue;
            GameRule r=new GameRule(entry);
            if(r.game.matches("[a-z0-9_-]{1,32}")&&r.version>0&&r.version<=65535)result.put(r.key(),r);
        }
        return result;
    }
    private void manageGames(){
        LinearLayout box=dialog("Games");
        if(!session.current()||stats==null||stats.optJSONArray("gamePolicies")==null){
            add(box,note("Connect to an updated server to manage games."),12);
            show(box,"Done");return;
        }
        java.util.Map<String,GameRule> stored=rules(),display=new java.util.TreeMap<>(stored);
        java.util.Map<String,Integer> counts=new java.util.HashMap<>();
        for(int i=0;i<rooms.length();i++){
            JSONObject room=rooms.optJSONObject(i);
            if(room==null)continue;
            String name=room.optString("game");int version=room.optInt("version",1);
            if(!name.matches("[a-z0-9_-]{1,32}")||version<1||version>65535)continue;
            GameRule r=new GameRule(name,version,8,0,0,true,true,true);
            display.putIfAbsent(r.key(),r);
            counts.put(r.key(),counts.getOrDefault(r.key(),0)+1);
        }
        add(box,action("Add game",MINT,()->editGame(new GameRule("",1,8,0,0,true,true,true),false)),12);
        add(box,note("Each game version has separate limits. Live games without saved settings use the server defaults."),10);
        for(GameRule r:display.values()){
            LinearLayout card=add(box,column(),12);
            card.setBackground(surface(BG,12,EDGE));pad(card,10,10);
            boolean saved=stored.containsKey(r.key());
            add(card,label(r.title(),17,WHITE,true),0);
            add(card,note((saved?"Saved":"Default")+"   ·   Active rooms "+counts.getOrDefault(r.key(),0)),4);
            add(card,note(r.summary()),6);
            add(card,action(saved?"Edit settings":"Set limits",BLUE,()->editGame(r,saved)),8);
        }
        show(box,"Done");
    }
    private EditText gameNumber(LinearLayout box,String name,int value){
        add(box,label(name,14,WHITE,true),10);
        EditText field=add(box,input(name,false,8),4);
        field.setInputType(android.text.InputType.TYPE_CLASS_NUMBER);
        field.setText(String.valueOf(value));return field;
    }
    private int gameValue(EditText field,int min,int max){
        String text=field.getText().toString().trim();
        int n=text.matches("[0-9]{1,8}")?Integer.parseInt(text):-1;
        if(n<min||n>max){field.requestFocus();field.setError("Enter "+min+" to "+max+".");return -1;}
        return n;
    }
    private void editGame(GameRule source,boolean saved){
        LinearLayout box=dialog(saved?"Edit game":"Add game");
        java.util.Map<String,GameRule> snapshot=rules();
        if(saved&&!sameRule(source,snapshot.get(source.key()))){toast("Settings changed. Reopen Games.");manageGames();return;}
        if(saved)add(box,note("Changing the ID or version saves a copy and keeps the original."),8);
        add(box,label("Game ID",14,WHITE,true),12);
        EditText name=add(box,input("Lowercase ID",false,64),5);name.setText(source.game);
        EditText version=gameNumber(box,"Version",source.version);
        EditText capacity=gameNumber(box,"Players per room (2–8)",source.capacity);
        add(box,note("Use 0 for unlimited rooms or total players. Legacy rooms hold two players."),10);
        EditText maxRooms=gameNumber(box,"Maximum rooms",source.rooms);
        EditText maxPlayers=gameNumber(box,"Maximum total players",source.players);
        CheckBox hosting=check(box,"Allow new hosts",source.hosting);
        CheckBox privacy=check(box,"Allow private rooms",source.privacy);
        CheckBox joins=check(box,"Allow new guest connections",source.joins);
        add(box,action("Review changes",MINT,()->{
            String slug=name.getText().toString().trim();
            if(!slug.matches("[a-z0-9_-]{1,32}")){
                name.requestFocus();name.setError("Use 1–32 lowercase letters, digits, underscores or dashes.");return;
            }
            int v=gameValue(version,1,65535);if(v<0)return;
            int cap=gameValue(capacity,2,8);if(cap<0)return;
            int limit=gameValue(maxRooms,0,65535);if(limit<0)return;
            int total=gameValue(maxPlayers,0,65535);if(total<0)return;
            GameRule r=new GameRule(slug,v,cap,limit,total,hosting.isChecked(),privacy.isChecked(),joins.isChecked());
            GameRule existing=snapshot.get(r.key());
            boolean overwrite=existing!=null&&(!saved||!source.key().equals(r.key()));
            confirm((overwrite?"Replace ":"Save ")+r.title()+"?",r.summary()+
                (overwrite?"\n\nThis replaces the saved settings for that game version.":""),
                overwrite?"Replace settings":"Save settings",overwrite?PINK:MINT,()->commitGame(r,existing,false));
        }),14);
        if(saved)add(box,action("Delete settings",PINK,()->confirm("Delete "+source.title()+"?",
            "This game version will return to the server defaults.","Delete settings",PINK,
            ()->commitGame(source,source,true))),8);
        add(box,action("Back to games",BLUE,this::manageGames),8);
        show(box);
    }
    private static boolean sameRule(GameRule a,GameRule b){
        return a==null?b==null:b!=null&&a.command().equals(b.command());
    }
    private void commitGame(GameRule rule,GameRule original,boolean delete){
        if(!session.current()||stats==null||stats.optJSONArray("gamePolicies")==null||!sameRule(original,rules().get(rule.key()))){
            toast("Server data changed. Reopen Games and review the settings.");session.poll();return;
        }
        session.command(delete?"game delete "+rule.key():rule.command(),delete?"Game settings deleted.":"Game settings saved.");
    }


    private void serverDetails() {
        JSONObject s = session.state;
        if (s == null) return;
        LinearLayout box = dialog("Server details");
        add(box,label(session.host,16,BLUE,true),5);
        if (!session.current()) add(box,label("Last known data",14,GOLD,true),8);
        JSONObject phones = object(s,"phoneSettings");
        info(box,"Username",phones.isNull("username") ? session.username : phones.optString("username"));
        info(box,"Hosting uptime",duration(s.optLong("uptime")/1000));
        info(box,"Current session",stats.optLong("joins")+" joins   ·   "+stats.optLong("packets")+" packets");
        info(box,"Relayed data",size(stats.optLong("bytes")));
        if (!s.isNull("certificate")) info(box,"TLS certificate",s.optString("certificate"));
        if (!s.isNull("bootEnabled")) info(box,"Windows startup",s.optBoolean("bootEnabled") ? "Enabled" : "Off");
        if (!s.isNull("phoneCount")) info(box,"Registered phones",String.valueOf(s.optInt("phoneCount")));
        if (s.optJSONObject("phoneSettings") != null) {
            TextView edit = add(box,action("Phone settings",MINT,this::phoneSettings),18);
            enable(edit,session.current());
        }
        if (!s.isNull("serverVersion")) info(box,"Server version",s.optString("serverVersion"));
        try {
            String version = getPackageManager().getPackageInfo(getPackageName(),0).versionName;
            if (!TextUtils.isEmpty(version)) info(box,"App version",version);
        } catch (android.content.pm.PackageManager.NameNotFoundException ignored) {
            // Keep the other details available if package metadata cannot be read.
        }
        add(box,note("Manage Windows startup on the server PC."),16);
        show(box,"Done");
    }

    private void phoneSettings() {
        JSONObject settings = object(session.state,"phoneSettings");
        LinearLayout box = dialog("Phone settings");
        if (!session.current() || !settings.has("allowNew")) {
            add(box,note("Waiting for updated settings. Open Server details again after the next refresh."),12);
            session.poll();
            show(box,"Done");
            return;
        }
        add(box,action("Change password",BLUE,() -> verifySettings("password","Change password",
            "This signs every phone out. Sign back in with the new password.",
            "Password changed. Sign in with your new password.")),16);
        boolean open = settings.optBoolean("allowNew");
        JSONArray devices = array(settings,"devices");
        add(box,label(open ? "One new phone allowed" : "New phones blocked",17,open ? GOLD : WHITE,true),20);
        add(box,note(open ? "The next new phone with the password can join. Access closes after it signs in." :
            "Only approved phones can sign in."),6);
        String choice = open ? "Block new phones" : "Allow next phone";
        TextView gate = add(box,action(choice,open ? BLUE : MINT,() -> verifySettings(open ? "lock" : "allow",
            choice,open ? "Approved phones keep access. New phones cannot sign in." :
            "The next new phone to sign in with your password will become an approved device.",
            open ? "New phones are blocked." : "One new phone may now sign in.")),10);
        if (!open && devices.length() >= 16) {
            enable(gate,false);
            add(box,note("Remove a phone before adding another."),6);
        }
        add(box,label("Approved phones   ·   "+devices.length(),17,WHITE,true),20);
        for (int i=0;i<devices.length();i++) {
            JSONObject d = devices.optJSONObject(i);
            if (d == null) continue;
            String name = d.optString("name","Phone");
            String id = d.optString("id");
            String added = timestamp(d.optString("added"));
            boolean own = d.optBoolean("own",true);
            LinearLayout card = add(box,column(),10);
            card.setBackground(surface(BG,12,EDGE));
            pad(card,12,12);
            add(card,label(name,16,WHITE,true),0);
            add(card,note("Added "+added),4);
            if (own) add(card,label("This phone",14,MINT,true),6);
            else if (id.matches("[0-9a-fA-F]{32}")) {
                add(card,action("Revoke access",PINK,() -> verifySettings("revoke "+id,"Revoke access",
                    name+"   ·   Added "+added+"\n\nThis phone will be signed out. New phones will also be blocked.",
                    "Access revoked for "+name+".")),10);
            }
        }
        show(box,"Done");
    }

    private boolean stillAvailable(String action) {
        if (!session.current()) return false;
        JSONObject settings = object(session.state,"phoneSettings");
        if (!settings.has("allowNew")) return false;
        if ("password".equals(action)) return true;
        if ("allow".equals(action)) return !settings.optBoolean("allowNew");
        if ("lock".equals(action)) return settings.optBoolean("allowNew");
        JSONArray devices = array(settings,"devices");
        for (int i=0;i<devices.length();i++) {
            JSONObject d = devices.optJSONObject(i);
            if (d != null && !d.optBoolean("own",true) && action.equals("revoke "+d.optString("id"))) return true;
        }
        return false;
    }

    private void verifySettings(String action,String title,String detail,String success) {
        boolean changing = "password".equals(action);
        LinearLayout box = dialog(title);
        add(box,note(detail),12);
        add(box,label("Current password",14,WHITE,true),18);
        EditText current = add(box,input("Current password",true,1024),6);
        EditText next = null, confirmation = null;
        if (changing) {
            add(box,label("New password",14,WHITE,true),14);
            next = add(box,input("15–128 characters",true,1024),6);
            confirmation = add(box,input("Confirm new password",true,1024),8);
        }
        final EditText replacement = next, confirm = confirmation;
        add(box,action(title,action.startsWith("revoke ") ? PINK : MINT,() -> {
            if (!stillAvailable(action)) {
                popup.dismiss();
                Toast.makeText(this,"Check the latest phone settings and try again.",Toast.LENGTH_LONG).show();
                session.poll();
                return;
            }
            if (current.length() == 0) { current.setError("Enter your current password."); return; }
            if (changing) {
                if (replacement.length() < 15 || replacement.length() > 128 ||
                        replacement.getText().toString().trim().isEmpty()) {
                    replacement.setError("Use 15 to 128 characters.");
                    return;
                }
                if (!TextUtils.equals(replacement.getText(),confirm.getText())) {
                    confirm.setError("The passwords don’t match.");
                    return;
                }
            }
            String old = current.getText().toString();
            String value = changing ? replacement.getText().toString() : null;
            current.setText("");
            if (changing) { replacement.setText(""); confirm.setText(""); }
            popup.dismiss();
            session.settings(action,old,value,success);
        }),18);
        show(box);
        passwordDialog = popup;
        passwordDialog.setOnDismissListener(d -> {
            current.setText("");
            if (changing) { replacement.setText(""); confirm.setText(""); }
            if (passwordDialog == d) passwordDialog = null;
        });
    }

    private static String localTime(long when){
        return java.time.Instant.ofEpochMilli(when).atZone(ZoneId.systemDefault())
            .format(DateTimeFormatter.ofPattern("MMM d, HH:mm:ss"));
    }

    private String lockSummary(){
        JSONObject settings=Protection.read(session.state);
        if(settings!=null && settings.optBoolean("automatic")){
            long until=settings.optLong("recoverAt");
            return until>0 ? "Automatic lockdown · Recovery scheduled for "+localTime(until) :
                "Automatic lockdown · Restore hosting manually.";
        }
        return "Multiplayer blocked until you restore hosting.";
    }

    private void protection(){
        JSONObject p=Protection.read(session.state);
        if(!lockControlReady() || Protection.command(p)==null){ session.poll(); return; }
        LinearLayout box=dialog("Server protection");
        boolean on=p.optBoolean("enabled");
        add(box,label("Automatic lockdown "+(on?"on":"off"),16,on?MINT:GOLD,true),12);
        if(session.state.optBoolean("lockdown"))add(box,label(lockSummary(),14,PINK,true),6);
        int mins=p.optInt("recovery");
        add(box,note("Sensitivity · "+p.optString("sensitivity")+
            "\nRecovery · "+(mins==0?"manual":mins+" min")),6);
        add(box,action("Protection settings",BLUE,this::editProtection),12);
        add(box,label("Incidents",17,WHITE,true),18);
        LinearLayout totals=add(box,row(),8);
        String[] levels={"Low","Medium","Critical"};
        int[] colors={BLUE,GOLD,PINK};
        for(int i=0;i<levels.length;i++){
            LinearLayout col=stretch(totals,column(),i==0?0:6);
            add(col,note(levels[i]),0);
            add(col,label(String.valueOf(p.optLong(levels[i].toLowerCase(Locale.ROOT))),18,colors[i],true),4);
        }
        add(box,label("Recent activity",17,WHITE,true),18);
        add(box,note("Snapshot · "+localTime(System.currentTimeMillis())+" on this phone"),4);
        add(box,action("Refresh activity",BLUE,this::protection),8);
        JSONArray history=array(p,"history");
        if(history.length()==0)add(box,note("No recent incidents."),12);
        for(int i=0;i<history.length();i++){
            JSONObject item=history.optJSONObject(i);
            if(item==null)continue;
            String level=item.optString("level","Event");
            int index=java.util.Arrays.asList(levels).indexOf(level);
            LinearLayout card=add(box,column(),10);
            card.setBackground(surface(BUTTON,12,0));
            pad(card,12,10);
            add(card,label(level,15,index<0?MINT:colors[index],true),0);
            add(card,note(localTime(item.optLong("at"))),3);
            add(card,label(item.optString("message"),14,WHITE,false),7);
            if(item.optInt("count")>0||item.optInt("sources")>0)
                add(card,note("Events · "+item.optInt("count")+"    Sources · "+item.optInt("sources")),6);
        }
        show(box,"Done");
    }

    private java.util.function.IntSupplier choices(LinearLayout box,String[] labels,int initial){
        int[] selected={initial};
        TextView[] buttons=new TextView[labels.length];
        Runnable paint=()->{
            for(int i=0;i<buttons.length;i++){
                buttons[i].setSelected(i==selected[0]);
                tint(buttons[i],i==selected[0]?MINT:BLUE);
            }
        };
        LinearLayout options=null;
        for(int i=0;i<labels.length;i++){
            if(i==0 || labels.length==4 && i==2)options=add(box,row(),6);
            final int index=i;
            buttons[i]=stretch(options,action(labels[i],BLUE,()->{selected[0]=index;paint.run();}),
                options.getChildCount()==0?0:5);
            pad(buttons[i],2,7);
        }
        paint.run();
        return ()->selected[0];
    }

    private void editProtection(){
        JSONObject p=Protection.read(session.state);
        final String version=Protection.version(session.state),target=session.host;
        if(!lockControlReady() || version==null){ toast("Refresh and reopen server protection.");session.poll();return; }
        LinearLayout box=dialog("Protection settings");
        CheckBox active=check(box,"Automatic lockdown",p.optBoolean("enabled"));
        add(box,note("Critical activity can close rooms and disconnect relay players. Temporary 10-minute bans still apply when this is off."),5);
        add(box,label("Sensitivity",16,WHITE,true),14);
        java.util.function.IntSupplier sensitivity=choices(box,new String[]{"Low","Normal","High"},
            java.util.Arrays.asList(Protection.SENSITIVITY).indexOf(p.optString("sensitivity")));
        add(box,note("High responds to smaller bursts of suspicious activity."),6);
        add(box,label("Recovery",16,WHITE,true),14);
        java.util.function.IntSupplier timer=choices(box,new String[]{"Manual","5 min","15 min","30 min"},
            java.util.Arrays.binarySearch(Protection.RECOVERY,p.optInt("recovery")));
        add(box,note("Only automatic lockdowns can reopen on a timer. Manual keeps hosting blocked until you restore it."),7);
        if(p.optBoolean("automatic"))
            add(box,label("Changing the timer restarts it now. Turning off automatic lockdown keeps hosting locked until you restore it.",14,GOLD,true),10);
        TextView save=add(box,action("Save protection",MINT,()->{
            popup.dismiss();
            if(!lockControlReady() || !TextUtils.equals(target,session.host) ||
                    !version.equals(Protection.version(session.state))){
                toast("Server status changed. Reopen protection and check the settings.");
                session.poll();return;
            }
            String cmd=Protection.command(active.isChecked(),Protection.SENSITIVITY[sensitivity.getAsInt()],
                Protection.RECOVERY[timer.getAsInt()]);
            if(cmd.equals(Protection.command(p))){ protection();return; }
            session.command(cmd,"Protection settings saved.");
        }),16);
        save.setFilterTouchesWhenObscured(true);
        show(box);
    }

    private boolean lockControlReady(){
        return session.authenticated && session.current() && session.state.opt("lockdown") instanceof Boolean;
    }

    private void emergencyAction(){
        if (!lockControlReady()) { session.poll(); return; }
        final boolean restore=session.state.optBoolean("lockdown");
        final String target=session.host;
        LinearLayout box=dialog(restore ? "Restore hosting?" : "Emergency lockdown");
        add(box,label(target,15,BLUE,true),10);
        add(box,note(restore ?
            "Allow new rooms and players again. Closed sessions will stay closed." :
            "Close all rooms, disconnect relay players and block new games. Direct peer games already in progress can continue."),12);
        if(!restore)add(box,label("Phone access stays on. Lockdown survives PC restarts until you restore hosting.",15,WHITE,true),14);
        TextView commit=add(box,action(restore ? "Restore hosting" : "Lock down now",restore ? MINT : PINK,()->{
            popup.dismiss();
            if(!lockControlReady() || !TextUtils.equals(target,session.host) || session.state.optBoolean("lockdown")!=restore){
                toast("Status changed. Refresh and try again.");
                session.poll();
                return;
            }
            session.command(restore ? "restore" : "lockdown",restore ? "Hosting restored." : "Lockdown active. Phone access remains on.");
        }),20);
        commit.setFilterTouchesWhenObscured(true);
        if(!restore){
            commit.setBackground(surface(0xffb32638,12,0));
            commit.setTextColor(WHITE);
        }
        show(box);
    }

    private void toggleHosting() {
        if (!session.current() || session.state.optBoolean("lockdown")) { session.poll(); return; }
        boolean stop = session.state.optBoolean("live");
        confirm(stop ? "Stop server?" : "Start server?",stop ?
            "All open rooms will close and active relay players will disconnect. Direct games already in progress can continue." :
            "The server will accept game listings and relay connections.",
            stop ? "Stop server" : "Start server",stop ? PINK : MINT,() -> {
                if (!session.current() || session.state.optBoolean("lockdown") || session.state.optBoolean("live") != stop) {
                    Toast.makeText(this,"Hosting status has changed.",Toast.LENGTH_SHORT).show();
                    return;
                }
                session.command(stop ? "stop" : "start",stop ? "Server stopped." : "Server started.");
            });
    }

    private void ban(String fixed) {
        LinearLayout box = dialog("Ban IP address");
        EditText field = add(box,input("IPv4 address",false,15),12);
        if (fixed != null) {
            field.setText(fixed);
            field.setFocusable(false);
            field.setKeyListener(null);
        }
        add(box,note("Duration"),14);
        RadioGroup choices = add(box,new RadioGroup(this),4);
        String[] labels = {"15 minutes","1 hour","24 hours","7 days","Permanent"};
        int[] minutes = {15,60,1440,10080,0};
        for (int i = 0; i < minutes.length; i++) {
            RadioButton option = new RadioButton(this);
            option.setText(labels[i]);
            option.setTextColor(i == 4 ? PINK : WHITE);
            option.setId(View.generateViewId());
            option.setMinHeight(dp(48));
            option.setButtonTintList(android.content.res.ColorStateList.valueOf(BLUE));
            choices.addView(option);
            if (i == 1) choices.check(option.getId());
        }
        add(box,action("Review ban",PINK,() -> {
            String ip = fixed == null ? field.getText().toString().trim() : fixed;
            if (!validIp(ip)) { field.setError("Enter a valid IPv4 address."); return; }
            int i = choices.indexOfChild(choices.findViewById(choices.getCheckedRadioButtonId()));
            if (i < 0) return;
            confirm((minutes[i] == 0 ? "Permanently ban " : "Ban ")+ip+"?",
                "Duration: "+labels[i]+"\n\nEveryone sharing this IP will lose access to listings and relays. Existing direct games can continue.",
                "Ban address",PINK,() -> session.command("ban "+ip+" "+minutes[i],"IP address banned."));
        }),14);
        show(box);
    }

    private static boolean validIp(String ip) {
        String[] octets = ip.split("\\.",-1);
        if (octets.length != 4) return false;
        for (String o : octets)
            if (!o.matches("0|[1-9][0-9]{0,2}") || Integer.parseInt(o) > 255) return false;
        return true;
    }
}

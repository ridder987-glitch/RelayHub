package net.relayhub.admin;

import android.app.Activity;
import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.*;
import android.graphics.drawable.*;
import android.os.Build;
import android.text.InputFilter;
import android.text.InputType;
import android.text.TextUtils;
import android.view.*;
import android.widget.*;
import static android.view.ViewGroup.LayoutParams.MATCH_PARENT;
import static android.view.ViewGroup.LayoutParams.WRAP_CONTENT;

/** The native controls share the desktop dashboard's colours. */
abstract class AdminViews extends Activity {
    int BG = 0xff0b111b, CARD = 0xff121c2b, EDGE = 0xff253448, BUTTON = 0xff1b2a3e,
        ACCENT = 0xff5ee8c5;
    static final int WHITE = 0xffeff5ff, GREY = 0xffa5b7cf, MINT = 0xff5ee8c5, BLUE = 0xff80b8ff,
        PINK = 0xfff8a7ad, GOLD = 0xffffcb70;
    int DARK_MINT = 0xff153636;
    static final int FILL = MATCH_PARENT, WRAP = WRAP_CONTENT;

    int dp(int units) { return Math.round(units * getResources().getDisplayMetrics().density); }
    void pad(View v, int x, int y) { v.setPadding(dp(x),dp(y),dp(x),dp(y)); }
    LinearLayout box(boolean row) {
        LinearLayout layout = new LinearLayout(this);
        layout.setOrientation(row ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
        if (row) layout.setGravity(Gravity.CENTER_VERTICAL);
        return layout;
    }
    LinearLayout column() { return box(false); }
    LinearLayout row() { return box(true); }

    <T extends View> T add(LinearLayout parent, T view, int top) {
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(
            parent.getOrientation() == LinearLayout.VERTICAL ? FILL : WRAP, WRAP);
        params.topMargin = dp(top);
        parent.addView(view, params);
        return view;
    }

    <T extends View> T stretch(LinearLayout row, T view, int gap) {
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(0, WRAP, 1);
        params.setMarginStart(dp(gap));
        row.addView(view, params);
        return view;
    }

    GradientDrawable surface(int color, int radius, int outline) {
        GradientDrawable drawable = new GradientDrawable();
        drawable.setCornerRadius(dp(radius));
        drawable.setColor(color);
        if (outline != 0) drawable.setStroke(dp(1),outline);
        return drawable;
    }

    void panel(View v, boolean selected) {
        v.setBackground(surface(CARD,16,selected ? BLUE : EDGE));
        pad(v,16,15);
    }

    TextView label(String text, int sp, int color, boolean bold) {
        TextView v = new TextView(this);
        v.setText(text);
        v.setTextColor(color);
        v.setTextSize(sp);
        v.setTypeface(Typeface.create(bold ? "sans-serif-medium" : "sans-serif", Typeface.NORMAL));
        v.setIncludeFontPadding(false);
        v.setBreakStrategy(android.text.Layout.BREAK_STRATEGY_SIMPLE);
        v.setHyphenationFrequency(android.text.Layout.HYPHENATION_FREQUENCY_NONE);
        return v;
    }

    TextView line(String text, int sp, int color) {
        TextView v = label(text, sp, color, true);
        v.setMaxLines(1);
        v.setEllipsize(TextUtils.TruncateAt.END);
        return v;
    }

    TextView note(String text) { return label(text, 14, GREY, false); }

    TextView action(String text, int accent, Runnable fn) {
        TextView button = new TextView(this) {
            @Override public CharSequence getAccessibilityClassName() { return Button.class.getName(); }
        };
        button.setText(text);
        button.setTextSize(15);
        button.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        button.setMinHeight(dp(48));
        button.setMinWidth(dp(48));
        button.setGravity(Gravity.CENTER);
        button.setFocusable(true);
        button.setOnClickListener(v -> fn.run());
        pad(button,12,8);
        tint(button,accent);
        return button;
    }

    void tint(TextView button,int accent) {
        boolean primary = accent == MINT;
        button.setTextColor(primary ? BG : accent);
        button.setBackground(new RippleDrawable(ColorStateList.valueOf(0x307fbfff),
            surface(primary ? ACCENT : BUTTON,12,0),null));
    }

    void enable(View button,boolean enabled) {
        button.setEnabled(enabled);
        button.setAlpha(enabled ? 1 : 0.5f);
    }

    EditText input(String hint, boolean secret, int length) {
        EditText value = new EditText(this);
        value.setHint(hint);
        value.setTextSize(16);
        value.setTextColor(WHITE);
        value.setHintTextColor(GREY);
        value.setSingleLine();
        value.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS |
            (secret ? InputType.TYPE_TEXT_VARIATION_PASSWORD : InputType.TYPE_TEXT_VARIATION_URI));
        value.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS);
        value.setImeOptions(android.view.inputmethod.EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING);
        value.setSaveEnabled(false);
        value.setFilters(new InputFilter[]{new InputFilter.LengthFilter(length)});
        value.setMinHeight(dp(52));
        value.setBackground(surface(BG,12,EDGE));
        pad(value,12,8);
        return value;
    }

    ScrollView scroll(View content) {
        ScrollView scroll = new ScrollView(this);
        scroll.setVerticalScrollBarEnabled(false);
        scroll.addView(content,new FrameLayout.LayoutParams(FILL,WRAP));
        return scroll;
    }

    // Coordinates in a 24 x 24 grid, rendered at the native display density.
    final class Symbol extends View {
        private final Paint pen = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final int kind;
        private final Drawable logo;
        private int color;
        Symbol(int kind,int color) {
            super(AdminViews.this);
            this.kind = kind;
            logo = kind == 4 ? AdminViews.this.getDrawable(R.drawable.console) : null;
            this.color = color;
            setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO);
        }
        void color(int value) { color = value; invalidate(); }
        @Override protected void onDraw(Canvas c) {
            float scale = Math.min(getWidth(),getHeight()) / 24f;
            c.translate((getWidth()-24*scale)/2,(getHeight()-24*scale)/2);
            c.scale(scale,scale);
            pen.setStrokeWidth(1.85f);
            pen.setStrokeCap(Paint.Cap.ROUND);
            pen.setStyle(Paint.Style.STROKE);
            pen.setColor(color);
            switch (kind) {
                case 0: // Server
                    for (int y : new int[]{4,14}) {
                        c.drawRoundRect(2,y,22,y+6,2,2,pen);
                        c.drawPoint(6,y+3,pen);
                        c.drawLine(15,y+3,18,y+3,pen);
                    }
                    break;
                case 1: // Players
                    c.drawCircle(9,8,3.5f,pen);
                    c.drawArc(2,14,16,25,180,180,false,pen);
                    c.drawArc(12,5,19,12,-70,140,false,pen);
                    c.drawArc(11,14,22,25,-70,70,false,pen);
                    break;
                case 2:
                    c.drawCircle(12,12,9,pen);
                    c.drawLine(6,6,18,18,pen);
                    break;
                case 3:
                    pen.setStrokeWidth(3.7f);
                    c.drawLine(5,13,5,20,pen);
                    c.drawLine(12,4,12,20,pen);
                    c.drawLine(19,9,19,20,pen);
                    break;
                default:
                    // The launcher vector has a 108-unit viewport with a 48-unit safe area.
                    if (logo != null) {
                        c.scale(.45f,.45f);
                        c.translate(-27,-27);
                        logo.setBounds(0,0,108,108);
                        logo.draw(c);
                    }
            }
        }
    }

    void edgeToEdge(View root) {
        Window window = getWindow();
        window.setStatusBarColor(Color.TRANSPARENT);
        window.setNavigationBarColor(Color.TRANSPARENT);
        window.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        if (Build.VERSION.SDK_INT >= 30) {
            window.setDecorFitsSystemWindows(false);
            root.setOnApplyWindowInsetsListener((v,i) -> {
                Insets safe = i.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout()
                        | WindowInsets.Type.ime());
                v.setPadding(safe.left,safe.top,safe.right,safe.bottom);
                return i;
            });
        } else {
            window.getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LAYOUT_STABLE |
                View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION);
            root.setOnApplyWindowInsetsListener((v,i) -> {
                int left = i.getSystemWindowInsetLeft(),top = i.getSystemWindowInsetTop();
                int right = i.getSystemWindowInsetRight(),bottom = i.getSystemWindowInsetBottom();
                if (Build.VERSION.SDK_INT >= 28 && i.getDisplayCutout() != null) {
                    DisplayCutout cut = i.getDisplayCutout();
                    left = Math.max(left,cut.getSafeInsetLeft());
                    right = Math.max(right,cut.getSafeInsetRight());
                    top = Math.max(top,cut.getSafeInsetTop());
                    bottom = Math.max(bottom,cut.getSafeInsetBottom());
                }
                v.setPadding(left,top,right,bottom);
                return i;
            });
        }
    }
}

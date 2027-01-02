package net.relayhub.admin;

import org.json.JSONObject;
import java.util.Arrays;

/** Accept only complete, supported settings. Never rewrite unknown values as defaults. */
final class Protection {
    static final String[] SENSITIVITY={"low","normal","high"};
    static final int[] RECOVERY={0,5,15,30};

    static JSONObject read(JSONObject state){
        JSONObject stats=state==null ? null : state.optJSONObject("stats");
        JSONObject admin=stats==null ? null : stats.optJSONObject("admin");
        return admin==null ? null : admin.optJSONObject("protection");
    }

    static String command(JSONObject settings){
        if(settings==null || !(settings.opt("enabled") instanceof Boolean) ||
            !Arrays.asList(SENSITIVITY).contains(settings.optString("sensitivity")) ||
            Arrays.binarySearch(RECOVERY,settings.optInt("recovery",-1))<0)return null;
        return command(settings.optBoolean("enabled"),settings.optString("sensitivity"),settings.optInt("recovery"));
    }

    static String command(boolean enabled,String sensitivity,int recovery){
        return "protection "+(enabled?"1":"0")+" "+sensitivity+" "+recovery;
    }

    static String version(JSONObject state){
        JSONObject settings=read(state);
        String value=command(settings);
        return value==null ? null : value+" "+state.optBoolean("lockdown")+" "+
            settings.optBoolean("automatic")+" "+settings.optLong("recoverAt");
    }
}

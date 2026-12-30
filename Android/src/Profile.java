package net.relayhub.admin;
import android.content.Context;
import android.net.Uri;
import java.net.URI;
import java.util.*;

final class Profile {
    final String host,lan,key;
    final int port;
    final byte[] pin=new byte[32];
    volatile boolean preferLan;

    static String address(String value) {
        String a=value.trim().toLowerCase(Locale.ROOT);
        if(a.isEmpty()||a.length()>253||!a.matches("[a-z0-9.\\[\\]:-]+"))throw new IllegalArgumentException();
        try {
            if(new URI("https",null,a,41648,"/",null,null).getHost()==null)throw new IllegalArgumentException();
        }catch(Exception e){throw new IllegalArgumentException();}
        return a;
    }
    Profile(String host,String lan,String port,String key){
        this.host=address(host);
        this.lan=lan.trim().isEmpty()?"":address(lan);
        if(!port.matches("[0-9]{1,5}"))throw new IllegalArgumentException();
        this.port=Integer.parseInt(port);
        if(this.port<1||this.port>65535||!key.matches("[0-9a-f]{64}"))throw new IllegalArgumentException();
        this.key=key;
        for(int i=0;i<32;i++)pin[i]=(byte)Integer.parseInt(key.substring(2*i,2*i+2),16);
    }
    static Profile parse(String raw){
        if(raw==null||raw.length()>2048)throw new IllegalArgumentException();
        Uri uri=Uri.parse(raw.trim());
        if(!"relayhub".equals(uri.getScheme())||!"pair".equals(uri.getEncodedAuthority())
                ||!"".equals(uri.getEncodedPath())||uri.getFragment()!=null)throw new IllegalArgumentException();
        for(String n:uri.getQueryParameterNames())
            if(!Arrays.asList("host","lan","port","pin").contains(n)||uri.getQueryParameters(n).size()!=1)
                throw new IllegalArgumentException();
        String host=uri.getQueryParameter("host"),lan=uri.getQueryParameter("lan"),
            port=uri.getQueryParameter("port"),pin=uri.getQueryParameter("pin");
        if(host==null||pin==null)throw new IllegalArgumentException();
        return new Profile(host,lan==null?"":lan,port==null?"41648":port,pin);
    }
    URI uri(boolean local,String path)throws Exception{
        return new URI("https",null,local?lan:host,port,"/admin/"+path,null,null);
    }
    String title(){return (host.contains(":")&&!host.startsWith("[")?"["+host+"]":host)+":"+port;}
    String encode(){return Uri.parse("relayhub://pair").buildUpon().appendQueryParameter("host",host)
        .appendQueryParameter("lan",lan).appendQueryParameter("port",""+port).appendQueryParameter("pin",key).build().toString();}
    static List<Profile> all(Context c){
        ArrayList<Profile> result=new ArrayList<>();
        for(String entry:c.getSharedPreferences("profiles",0).getString("list","").split("\n")){
            try{result.add(parse(entry));}catch(IllegalArgumentException invalid){}
        }
        return result;
    }
    static Profile current(Context c){List<Profile> list=all(c);return list.isEmpty()?null:list.get(0);}
    static String id(Context c){Profile p=current(c);return p==null?"unpaired":p.key;}
    void save(Context c,boolean remove){
        StringBuilder b=new StringBuilder();
        if(!remove)b.append(encode()).append('\n');
        for(Profile p:all(c))if(!p.key.equals(key))b.append(p.encode()).append('\n');
        c.getSharedPreferences("profiles",0).edit().putString("list",b.toString()).apply();
    }
}

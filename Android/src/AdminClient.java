package net.relayhub.admin;

import android.content.Context;
import android.os.Build;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.math.BigInteger;
import java.net.ConnectException;
import java.net.NoRouteToHostException;
import java.net.Proxy;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.net.UnknownHostException;
import java.nio.charset.StandardCharsets;
import java.security.KeyPairGenerator;
import java.security.KeyStore;
import java.security.MessageDigest;
import java.security.Principal;
import java.security.PrivateKey;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.security.spec.ECGenParameterSpec;
import java.util.Arrays;

import java.util.Date;
import java.util.concurrent.atomic.AtomicReference;
import javax.net.ssl.HttpsURLConnection;
import javax.net.ssl.KeyManager;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLEngine;
import javax.net.ssl.SSLException;
import javax.net.ssl.SSLPeerUnverifiedException;
import javax.net.ssl.SSLSession;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509ExtendedKeyManager;
import javax.net.ssl.X509TrustManager;
import javax.security.auth.x500.X500Principal;

/** Blocking network methods belong on the app's background executor. */
final class AdminClient {
    private static final String STORE = "AndroidKeyStore";
    private final String ALIAS;
    private final AtomicReference<String> session = new AtomicReference<>();
    private final Profile endpoint;
    AdminClient(Context context) {
        endpoint=Profile.current(context);
        ALIAS="relayhub.client."+(endpoint==null?"unpaired":endpoint.key);
    }
    boolean authenticated() { return session.get() != null; }
    boolean paired() { return authenticated(); }
    String host() { Profile e = endpoint; return e == null ? "" : e.title(); }

    synchronized void login(String username, String password) throws Exception {
        if(endpoint==null)throw new IOException("Add a server before signing in.");
        if (username == null || !username.trim().matches("[A-Za-z0-9._-]{1,32}"))
            throw new IOException("Enter the username chosen in Windows Settings.");
        if (password == null || password.length() < 15 || password.length() > 128)
            throw new IOException("Enter a password with 15 to 128 characters.");
        try {
            if (!keys().containsAlias(ALIAS)) generate(ALIAS);
        } catch (Exception failure) {
            throw new IOException("Cannot open the phone's secure signing key.");
        }
        String name = Build.MODEL.replaceAll("[^a-zA-Z0-9 ._-]", "").trim();
        if (name.isEmpty()) name = "Android";
        JSONObject body = new JSONObject().put("username", username.trim()).put("password", password)
                .put("name", name.substring(0, Math.min(name.length(), 36)));
        JSONObject result;
        try { result = request("login", body, null); }
        finally { body.remove("password"); }
        Object token = result.remove("session");
        if (!Boolean.TRUE.equals(result.opt("ok")) || !(token instanceof String) ||
                !((String)token).matches("[a-zA-Z0-9._~+/-]{1,1024}={0,2}"))
            throw new IOException("The server did not confirm login.");
        session.set((String)token);
    }

    private String requireSession() throws IOException {
        String token = session.get();
        if (token == null) throw new IOException("Sign in to continue.");
        return token;
    }

    JSONObject status() throws Exception { return request("status", null, requireSession()); }

    void settings(String action, String password, String replacement) throws Exception {
        JSONObject body = new JSONObject().put("command", action).put("password", password);
        if ("password".equals(action)) body.put("replacement", replacement);
        try {
            JSONObject reply = request("settings", body, requireSession());
            if (!reply.optBoolean("ok")) throw new IOException("Settings could not be confirmed.");
            if ("password".equals(action)) session.set(null);
        } finally {
            body.remove("password");
            body.remove("replacement");
        }
    }

    JSONObject command(String command) throws Exception {
        if (command == null || command.trim().isEmpty()) throw new IOException("No command selected.");
        return request("command", new JSONObject().put("command", command), requireSession());
    }

    synchronized void logout() {
        String previous = session.getAndSet(null);
        if (previous == null) return;
        try { request("logout", new JSONObject(), previous); }
        catch (Exception unavailable) { /* Local logout works offline. The server expires old sessions. */ }
    }

    private static KeyStore keys() throws Exception {
        KeyStore ks = KeyStore.getInstance(STORE);
        ks.load(null);
        return ks;
    }

    private static void generate(String alias) throws Exception {
        long now = System.currentTimeMillis();
        KeyPairGenerator gen = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, STORE);
        gen.initialize(new KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_SIGN | KeyProperties.PURPOSE_VERIFY)
                .setAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"))
                // Android's TLS provider may supply a precomputed ECDSA digest.
                .setDigests(KeyProperties.DIGEST_SHA256, KeyProperties.DIGEST_NONE)
                .setCertificateSubject(new X500Principal("CN=RelayHub"))
                .setCertificateSerialNumber(BigInteger.valueOf(now))
                .setCertificateNotBefore(new Date(now - 300000L))
                .setCertificateNotAfter(new Date(now + 3650L * 86400000L))
                .build());
        gen.generateKeyPair();
        X509Certificate cert = (X509Certificate) keys().getCertificate(alias);
        cert.verify(cert.getPublicKey());
    }

    // A fresh TLS context offers this one AndroidKeyStore key only. The PC
    // enrolls a public-key hash and does not maintain an issuer allowlist.
    private static final class Identity extends X509ExtendedKeyManager {
        final String alias;
        final PrivateKey key;
        final X509Certificate certificate;

        Identity(String alias) throws Exception {
            this.alias = alias;
            KeyStore ks = keys();
            key = (PrivateKey) ks.getKey(alias, null);
            certificate = (X509Certificate) ks.getCertificate(alias);
            if (key == null || certificate == null) throw new IOException("The phone signing key is unavailable.");
            certificate.checkValidity();
        }

        @Override public String[] getClientAliases(String type, Principal[] issuers) {
            return "EC".equalsIgnoreCase(type) ? new String[]{alias} : null;
        }
        @Override public String chooseClientAlias(String[] types, Principal[] issuers, Socket socket) {
            if (types != null) for (String type : types) if ("EC".equalsIgnoreCase(type)) return alias;
            return null;
        }
        @Override public String chooseEngineClientAlias(String[] types, Principal[] issuers, SSLEngine engine) {
            return chooseClientAlias(types, issuers, null);
        }
        @Override public X509Certificate[] getCertificateChain(String name) {
            return alias.equals(name) ? new X509Certificate[]{certificate} : null;
        }
        @Override public PrivateKey getPrivateKey(String name) { return alias.equals(name) ? key : null; }
        @Override public String[] getServerAliases(String type, Principal[] issuers) { return null; }
        @Override public String chooseServerAlias(String type, Principal[] issuers, Socket socket) { return null; }
    }

    // The profile SPKI identifies this PC even if its address changes.
    // Check the leaf both during the handshake and on the exact HTTPS session.
    private static final class ServerPin implements X509TrustManager {
        private final byte[] expected;
        ServerPin(byte[] expected) { this.expected = expected.clone(); }

        private void verify(X509Certificate leaf) throws CertificateException {
            leaf.checkValidity();
            try {
                byte[] digest = MessageDigest.getInstance("SHA-256").digest(leaf.getPublicKey().getEncoded());
                if (!MessageDigest.isEqual(expected, digest)) throw new CertificateException("Server key mismatch.");
            } catch (java.security.NoSuchAlgorithmException e) {
                throw new CertificateException("SHA-256 unavailable.");
            }
        }
        @Override public void checkServerTrusted(X509Certificate[] chain, String auth) throws CertificateException {
            if (chain == null || chain.length == 0 || chain[0] == null) throw new CertificateException("No server certificate.");
            verify(chain[0]);
        }
        @Override public void checkClientTrusted(X509Certificate[] chain, String auth) throws CertificateException {
            throw new CertificateException("Client trust is unsupported.");
        }
        @Override public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
        boolean matches(SSLSession session) {
            try {
                java.security.cert.Certificate[] peer = session.getPeerCertificates();
                if (peer.length == 0 || !(peer[0] instanceof X509Certificate)) return false;
                verify((X509Certificate)peer[0]);
                return true;
            } catch (SSLPeerUnverifiedException | CertificateException invalid) { return false; }
        }
    }

    private static final class Offline extends IOException {
        private static final long serialVersionUID = 1L;
        Offline() { super("Cannot reach the PC. Check its address and your network."); }
    }

    private JSONObject request(String path, JSONObject body, String token) throws Exception {
        Profile e = endpoint;
        if (e == null) throw new IOException("Server configuration unavailable.");
        boolean local = e.preferLan;
        try {
            try {
                return send(e, path, body, local, token);
            } catch (Offline offline) {
                if (e.lan.isEmpty() || e.lan.equalsIgnoreCase(e.host)) throw offline;
                JSONObject result = send(e, path, body, !local, token);
                e.preferLan = !local;
                return result;
            }
        } catch (SSLException invalid) {
            throw new IOException("Secure connection failed. Check the server key and device clocks.");
        } catch (SocketTimeoutException timeout) {
            throw new IOException("Server reply timed out. Refresh before trying again.");
        } catch (java.security.GeneralSecurityException invalid) {
            throw new IOException("Cannot use the phone signing key. Check the device clock.");
        }
    }

    private HttpsURLConnection secureConnection(Profile e, String path, boolean local) throws Exception {
        ServerPin pin = new ServerPin(e.pin);
        SSLContext tls = SSLContext.getInstance("TLS");
        tls.init(new KeyManager[]{new Identity(ALIAS)}, new TrustManager[]{pin}, null);
        HttpsURLConnection http = (HttpsURLConnection) e.uri(local, path).toURL().openConnection(Proxy.NO_PROXY);
        http.setSSLSocketFactory(tls.getSocketFactory());
        http.setHostnameVerifier((host, session) -> pin.matches(session));
        http.setInstanceFollowRedirects(false);
        http.setUseCaches(false);
        http.setConnectTimeout(5000);
        http.setReadTimeout(10000);
        return http;
    }

    private JSONObject send(Profile e, String path, JSONObject body, boolean local, String token) throws Exception {
        HttpsURLConnection http=secureConnection(e,path,local);
        http.setRequestProperty("Accept", "application/json");
        if (token != null) http.setRequestProperty("Authorization", "Bearer " + token);
        http.setRequestProperty("Connection", "close");
        byte[] data = body == null ? null : body.toString().getBytes(StandardCharsets.UTF_8);
        try {
            if (body != null) {
                http.setRequestMethod("POST");
                http.setDoOutput(true);
                http.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                http.setFixedLengthStreamingMode(data.length);
            }
            // Only a failed connection before opening the body can try a second
            // address. Never replay a mutation after a write or a reply timeout.
            try {
                http.connect();
            } catch (ConnectException | UnknownHostException | NoRouteToHostException | SocketTimeoutException unavailable) {
                throw new Offline();
            }
            if (data != null) try (OutputStream stream = http.getOutputStream()) { stream.write(data); }
            int code = http.getResponseCode();
            boolean success = code >= 200 && code < 300;
            if (code == 401) {
                if (token != null) session.compareAndSet(token, null);
                throw new IOException("Session expired. Sign in again.");
            }
            if (code == 403) throw new IOException("Check your username, password and phone approval on the PC.");
            if (code == 429) throw new IOException("Too many requests. Wait a minute and try again.");
            if (success && path.equals("logout")) return new JSONObject();
            if (code >= 300 && code < 400) throw new IOException("The server attempted a redirect.");
            try (InputStream in = success ? http.getInputStream() : http.getErrorStream()) {
                if (in == null) throw new IOException("Server error (HTTP " + code + ").");
                ByteArrayOutputStream out = new ByteArrayOutputStream();
                byte[] block = new byte[8192];
                int n;
                while ((n = in.read(block)) != -1) {
                    if (out.size() + n > 1024 * 1024) throw new IOException("Response too large.");
                    out.write(block, 0, n);
                }
                JSONObject result;
                try { result = new JSONObject(out.toString("UTF-8")); }
                catch (JSONException bad) { throw new IOException("Invalid server response (HTTP " + code + ")."); }
                // Never surface raw server responses, which could contain credentials.
                if (!success) throw new IOException("Request failed (HTTP " + code + ").");
                return result;
            }
        } finally {
            if (data != null) Arrays.fill(data, (byte)0);
            http.disconnect();
        }
    }

    void enableWatch() throws Exception {
        if (!request("watch",new JSONObject(),requireSession()).optBoolean("ok"))
            throw new IOException("Could not enable live monitoring.");
    }

    static final class WatchDenied extends IOException {}
    private volatile HttpsURLConnection openStream;
    private volatile boolean cancelled;
    void cancelWatch() {
        cancelled=true;
        HttpsURLConnection stream=openStream;
        if(stream!=null)stream.disconnect();
    }
    boolean endWatch(){
        Profile e=endpoint;
        if(e==null)return false;
        for(int i=0;i<2;i++){
            boolean local=i==0?e.preferLan:!e.preferLan;
            if(local&&e.lan.isEmpty())continue;
            HttpsURLConnection http=null;
            try{
                http=secureConnection(e,"watch",local);
                http.setRequestMethod("DELETE");
                int code=http.getResponseCode();
                return code==200||code==403;
            }catch(Exception ignored){}finally{if(http!=null)http.disconnect();}
        }
        return false;
    }
    void stream(String epoch,long cursor,java.util.function.Consumer<JSONObject> listener) throws Exception {
        Profile e=endpoint;
        if(e==null)throw new WatchDenied();
        for(int i=0;i<2&&!cancelled;i++){
            boolean local=i==0?e.preferLan:!e.preferLan;
            HttpsURLConnection http=secureConnection(e,"watch",local);
            openStream=http;
            boolean live=false;
            try{
                if(cancelled)return;
                http.setReadTimeout(45000);
                http.setRequestProperty("Accept","application/x-ndjson");
                http.setRequestProperty("Accept-Encoding","identity");
                if(!epoch.isEmpty()){
                    http.setRequestProperty("X-Watch-Epoch",epoch);
                    http.setRequestProperty("X-Watch-After",Long.toString(cursor));
                }
                int code=http.getResponseCode();
                if(code==401||code==403||code==404)throw new WatchDenied();
                if(code!=200)throw new IOException("Monitor unavailable.");
                live=true;e.preferLan=local;
                try(java.io.BufferedReader reader=new java.io.BufferedReader(
                    new java.io.InputStreamReader(http.getInputStream(),StandardCharsets.UTF_8))){
                    String line;
                    while(!cancelled&&(line=reader.readLine())!=null){
                        if(line.length()>2048)throw new IOException("Unexpected monitor response.");
                        JSONObject event=new JSONObject(line);
                        if(!event.getString("epoch").matches("[0-9a-f]{32}"))throw new IOException("Invalid stream.");
                        if(!cancelled)listener.accept(event);
                    }
                    if(!cancelled)throw new IOException("Monitor disconnected.");
                    return;
                }
            }catch(WatchDenied|SSLException ex){throw ex;}
            catch(IOException ex){
                if(live||i>0||e.lan.isEmpty()||e.host.equalsIgnoreCase(e.lan))throw ex;
            }finally{openStream=null;http.disconnect();}
        }
    }
}

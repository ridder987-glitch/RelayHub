package net.relayhub.admin;

import android.app.Activity;
import android.app.KeyguardManager;
import android.content.pm.PackageManager;
import android.hardware.biometrics.BiometricManager;
import android.hardware.biometrics.BiometricPrompt;
import android.os.Build;
import android.os.CancellationSignal;
import android.os.Handler;
import android.os.Looper;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyInfo;
import android.security.keystore.KeyPermanentlyInvalidatedException;
import android.security.keystore.KeyProperties;
import android.util.AtomicFile;

import java.io.DataInputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.security.InvalidKeyException;
import java.security.KeyStore;
import java.util.Arrays;
import java.util.concurrent.Executor;
import java.util.concurrent.Executors;
import java.util.function.BiConsumer;
import java.util.function.Consumer;
import javax.crypto.BadPaddingException;
import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.SecretKeyFactory;
import javax.crypto.spec.GCMParameterSpec;

/** Activity-scoped, called on the main thread. Cancel in onStop. */
final class BiometricLogin {
    private static final String STORE = "AndroidKeyStore";
    private final String ALIAS;
    // A replacement server key requires a new password login, even after an app update.
    private final byte[] CONTEXT;
    private static final int IV = 12, TAG = 16, PLAIN = 2 + 2 * (32 + 128);
    private static final String UNAVAILABLE = "Biometric sign-in is unavailable. Use your password.";
    private static final String RESET = "Sign in with your password to set up biometrics again.";
    private static final Executor WORK = Executors.newSingleThreadExecutor();
    private final Handler main = new Handler(Looper.getMainLooper());
    private final Activity activity;
    private final AtomicFile file;
    private Attempt active;

    BiometricLogin(Activity activity) {
        this.activity = activity;
        ALIAS="relayhub.signin."+Profile.id(activity);
        CONTEXT=ALIAS.getBytes(StandardCharsets.UTF_8);
        file = new AtomicFile(new File(activity.getNoBackupFilesDir(), ALIAS+".bin"));
    }

    @SuppressWarnings("deprecation")
    boolean available() {
        try {
            if (Build.VERSION.SDK_INT < 28) return false;
            if (Build.VERSION.SDK_INT == 28) {
                return activity.getPackageManager().hasSystemFeature(PackageManager.FEATURE_FINGERPRINT)
                        && activity.getSystemService(KeyguardManager.class).isDeviceSecure();
            }
            BiometricManager manager = activity.getSystemService(BiometricManager.class);
            return manager != null && (Build.VERSION.SDK_INT >= 30
                    ? manager.canAuthenticate(BiometricManager.Authenticators.BIOMETRIC_STRONG)
                    : manager.canAuthenticate()) == BiometricManager.BIOMETRIC_SUCCESS;
        } catch (RuntimeException unsupported) { return false; }
    }

    boolean enabled() { return file.getBaseFile().isFile(); }
    boolean busy() { return active != null; }

    void save(String username, String password, Runnable onSaved, Consumer<String> onError) {
        if (username == null || !username.matches("[A-Za-z0-9._-]{1,32}") ||
                password == null || password.length() < 15 || password.length() > 128) {
            onError.accept("Sign in with your password before enabling biometrics.");
            return;
        }
        // A fixed-size buffer hides lengths and can be wiped on cancellation.
        ByteBuffer input = ByteBuffer.allocate(PLAIN);
        input.put((byte) username.length()).put((byte) password.length());
        input.asCharBuffer().put(username).put(password);
        begin(new Attempt(input.array(), onSaved, null, onError));
    }

    void unlock(BiConsumer<String,String> onCredentials, Consumer<String> onError) {
        begin(new Attempt(null, null, onCredentials, onError));
    }

    private void begin(Attempt next) {
        if (busy() || !available()) {
            next.wipe();
            next.error.accept(busy() ? "Finish the current prompt first." : UNAVAILABLE);
            return;
        }
        active = next;
        WORK.execute(next::prepare);
    }

    void cancel() {
        Attempt old = active;
        active = null;
        if (old != null) {
            old.wipe();
            old.signal.cancel();
        }
    }

    static void forget(Activity a,String id){
        String alias="relayhub.signin."+id;
        new AtomicFile(new File(a.getNoBackupFilesDir(),alias+".bin")).delete();
        try { keyStore().deleteEntry(alias); } catch(Exception ignored){}
    }
    boolean clear() {
        cancel();
        file.delete();
        try {
            keyStore().deleteEntry(ALIAS);
            return !enabled();
        } catch (Exception unavailable) { return false; }
    }

    private static KeyStore keyStore() throws Exception {
        KeyStore store = KeyStore.getInstance(STORE);
        store.load(null);
        return store;
    }

    @SuppressWarnings("deprecation")
    private SecretKey key(boolean saving) throws Exception {
        SecretKey key = (SecretKey) keyStore().getKey(ALIAS, null);
        if (key == null) {
            if (!saving) throw new KeyPermanentlyInvalidatedException();
            KeyGenParameterSpec.Builder spec = new KeyGenParameterSpec.Builder(ALIAS,
                    KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                    .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                    .setKeySize(256).setUserAuthenticationRequired(true)
                    .setInvalidatedByBiometricEnrollment(true);
            if (Build.VERSION.SDK_INT >= 30)
                spec.setUserAuthenticationParameters(0, KeyProperties.AUTH_BIOMETRIC_STRONG);
            else spec.setUserAuthenticationValidityDurationSeconds(-1);
            KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, STORE);
            generator.init(spec.build());
            key = generator.generateKey();
        }
        KeyInfo info = (KeyInfo) SecretKeyFactory.getInstance(key.getAlgorithm(), STORE)
                .getKeySpec(key, KeyInfo.class);
        if (!info.isInsideSecureHardware() || !info.isUserAuthenticationRequired() ||
                !info.isUserAuthenticationRequirementEnforcedBySecureHardware() ||
                info.getUserAuthenticationValidityDurationSeconds() > 0 ||
                (Build.VERSION.SDK_INT >= 30 &&
                        info.getUserAuthenticationType() != KeyProperties.AUTH_BIOMETRIC_STRONG))
            throw new InvalidKeyException();
        return key;
    }

    private final class Attempt {
        final CancellationSignal signal = new CancellationSignal();
        final Runnable saved;
        final BiConsumer<String,String> unlocked;
        final Consumer<String> error;
        final byte[] input;
        byte[] blob;

        Attempt(byte[] input, Runnable saved, BiConsumer<String,String> unlocked, Consumer<String> error) {
            this.input = input;
            this.saved = saved;
            this.unlocked = unlocked;
            this.error = error;
        }

        void wipe() { if (input != null) Arrays.fill(input, (byte) 0); }
        boolean current() {
            if (active != this) return false;
            if (!activity.isFinishing() && !activity.isDestroyed()) return true;
            cancel();
            return false;
        }

        void fail(String message, boolean invalidated) {
            if (!current()) return;
            active = null;
            wipe();
            if (invalidated) clear();
            error.accept(message);
        }

        void prepare() {
            try {
                if (signal.isCanceled()) return;
                SecretKey secret = key(input != null);
                Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
                blob = new byte[IV + PLAIN + TAG];
                if (input != null) {
                    cipher.init(Cipher.ENCRYPT_MODE, secret);
                    byte[] iv = cipher.getIV();
                    if (iv.length != IV) throw new InvalidKeyException();
                    System.arraycopy(iv, 0, blob, 0, IV);
                } else {
                    try (DataInputStream in = new DataInputStream(file.openRead())) {
                        in.readFully(blob);
                        if (in.read() != -1) throw new IOException();
                    } catch (IOException missing) {
                        main.post(() -> fail(RESET, true));
                        return;
                    }
                    cipher.init(Cipher.DECRYPT_MODE, secret, new GCMParameterSpec(8 * TAG, blob, 0, IV));
                }
                main.post(() -> prompt(cipher));
            } catch (KeyPermanentlyInvalidatedException changed) {
                main.post(() -> fail(RESET, true));
            } catch (Exception unavailable) {
                main.post(() -> fail(UNAVAILABLE, false));
            }
        }

        void prompt(Cipher cipher) {
            if (!current()) return;
            try {
                String cancelled = input == null ? "Use your password to sign in." : "Biometric setup cancelled.";
                BiometricPrompt.Builder builder = new BiometricPrompt.Builder(activity)
                        .setTitle(input == null ? "Sign in to RelayHub" : "Enable biometric sign-in")
                        .setNegativeButton(input == null ? "Use password" : "Cancel", main::post,
                                (dialog, which) -> fail(cancelled, false));
                if (Build.VERSION.SDK_INT >= 30)
                    builder.setAllowedAuthenticators(BiometricManager.Authenticators.BIOMETRIC_STRONG);
                // API 28–29 enforce strong biometrics through CryptoObject and the per-use key.
                builder.build().authenticate(new BiometricPrompt.CryptoObject(cipher), signal, main::post,
                        new BiometricPrompt.AuthenticationCallback() {
                            @Override public void onAuthenticationError(int code, CharSequence ignored) {
                                fail(code == BiometricPrompt.BIOMETRIC_ERROR_USER_CANCELED ||
                                        code == BiometricPrompt.BIOMETRIC_ERROR_CANCELED ? cancelled : UNAVAILABLE, false);
                            }
                            @Override public void onAuthenticationSucceeded(BiometricPrompt.AuthenticationResult result) {
                                if (!current()) return;
                                if (result.getCryptoObject() == null || result.getCryptoObject().getCipher() != cipher) {
                                    fail(UNAVAILABLE, false);
                                    return;
                                }
                                finish(cipher);
                            }
                        });
            } catch (RuntimeException unsupported) { fail(UNAVAILABLE, false); }
        }

        void finish(Cipher cipher) {
            String username = null, password = null;
            byte[] plain = null;
            try {
                cipher.updateAAD(CONTEXT);
                if (input != null) {
                    byte[] encrypted = cipher.doFinal(input);
                    if (encrypted.length != PLAIN + TAG) throw new IOException();
                    System.arraycopy(encrypted, 0, blob, IV, encrypted.length);
                    FileOutputStream out = file.startWrite();
                    try {
                        out.write(blob);
                        file.finishWrite(out);
                    } catch (IOException e) {
                        file.failWrite(out);
                        throw e;
                    }
                    if (!Arrays.equals(blob, file.readFully())) throw new IOException();
                } else {
                    plain = cipher.doFinal(blob, IV, PLAIN + TAG);
                    ByteBuffer data = ByteBuffer.wrap(plain);
                    int n = data.get() & 255, p = data.get() & 255;
                    if (n < 1 || n > 32 || p < 15 || p > 128) throw new BadPaddingException();
                    username = data.asCharBuffer().subSequence(0, n).toString();
                    password = data.asCharBuffer().subSequence(n, n + p).toString();
                }
            } catch (BadPaddingException invalid) {
                fail(RESET, true);
                return;
            } catch (Exception unavailable) {
                fail(UNAVAILABLE, false);
                return;
            } finally {
                wipe();
                if (plain != null) Arrays.fill(plain, (byte) 0);
            }
            active = null;
            if (input != null) saved.run();
            else unlocked.accept(username, password);
        }
    }
}

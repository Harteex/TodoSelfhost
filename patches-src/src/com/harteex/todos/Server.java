package com.harteex.todos;

import android.app.Activity;
import android.content.Context;
import android.content.SharedPreferences;
import android.util.Log;
import android.view.View;
import android.widget.EditText;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URI;
import java.net.URL;
import java.util.Locale;
import org.json.JSONObject;

/**
 * Server address chosen at sign-in, stored per account.
 *
 * The app's URLs use the prefix {@link #PLACEHOLDER} in smali; the hooks (marked
 * "# PATCH: server per account") pass them through forUser / forUserId / forSignIn, which swap the prefix
 * for the right server:
 *  - an account's own server once it's signed in (stored by user id, set when the account is saved);
 *  - during a sign-in: the "pending" server, i.e. the one typed on the sign-in screen (checked against
 *    /.well-known/todo-server first), or for a re-login of an existing (locked) account its own server.
 * With no server known the placeholder stays: ".invalid" never resolves, so such a request just fails.
 * The token API is built once at startup, so it gets an OkHttp interceptor instead ({@link TokenInterceptor}).
 */
public final class Server {
    private static final String TAG = "Server";
    /** URL prefix in the patched smali that gets replaced. */
    static final String PLACEHOLDER = "https://server.invalid";
    private static final String PREFS = "selfhost_servers";
    private static final String KEY_PENDING = "pending";

    private static volatile Context app;
    /** Server that passed the check, waiting for the second J5 call (UI thread only). */
    private static String verified;
    /** Account whose refresh token the next token request on this thread sends (set by s.p()). */
    private static final ThreadLocal<String> tokenUser = new ThreadLocal<>();

    private Server() {
    }

    // ---- storage -------------------------------------------------------------------------------------

    /** Hook: Application.onMAMCreate. */
    public static void init(Context context) {
        app = context.getApplicationContext();
    }

    private static SharedPreferences prefs() {
        Context c = app;
        return c == null ? null : c.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
    }

    private static String userKey(String userId) {
        return "user:" + userId.toLowerCase(Locale.ROOT);
    }

    private static String pending() {
        SharedPreferences p = prefs();
        return p == null ? null : p.getString(KEY_PENDING, null);
    }

    /** Server of an account; unknown account = one being signed in right now. */
    static String serverFor(String userId) {
        SharedPreferences p = prefs();
        if (p == null) {
            return PLACEHOLDER;
        }
        if (userId != null) {
            String s = p.getString(userKey(userId), null);
            if (s != null) {
                return s;
            }
        }
        return p.getString(KEY_PENDING, PLACEHOLDER);
    }

    static String signInServer() {
        String s = pending();
        return s == null ? PLACEHOLDER : s;
    }

    /** Hook: UserManager.P() (account added or updated). A new account gets the pending server. */
    public static void userSaved(com.microsoft.todos.auth.UserInfo user) {
        SharedPreferences p = prefs();
        String id = user == null ? null : user.t();
        if (p == null || id == null || p.contains(userKey(id))) {
            return;
        }
        String s = p.getString(KEY_PENDING, null);
        if (s == null) {
            return;
        }
        p.edit().putString(userKey(id), s).remove(KEY_PENDING).commit();
        Log.i(TAG, "account stored with server " + s);
    }

    /**
     * Hook: UserManager.x() (account removed, e.g. signed out): forget its server. "pending" is left alone: a
     * re-login may have set it just before (relogin()), and a new sign-in always sets it anyway.
     */
    public static void userRemoved(com.microsoft.todos.auth.UserInfo user) {
        SharedPreferences p = prefs();
        String id = user == null ? null : user.t();
        if (p != null && id != null) {
            p.edit().remove(userKey(id)).commit();
        }
    }

    /**
     * Hook: re-login of an existing account (UserManager.o() builds the re-login screen, the sign-in presenter's
     * b0() when an account is picked). A rejected account isn't removed, just locked: its own server becomes
     * the pending one, used by the sign-in and filled into the empty server field.
     */
    public static void relogin(com.microsoft.todos.auth.UserInfo user) {
        SharedPreferences p = prefs();
        String id = user == null ? null : user.t();
        String s = p == null || id == null ? null : p.getString(userKey(id), null);
        if (s != null) {
            p.edit().putString(KEY_PENDING, s).commit();
        }
    }

    // ---- URLs ----------------------------------------------------------------------------------------

    static String replace(String url, String server) {
        if (url == null) {
            return null;
        }
        int i = url.indexOf(PLACEHOLDER);
        return i < 0 ? url : url.substring(0, i) + server + url.substring(i + PLACEHOLDER.length());
    }

    /** Hook: sync base URL (NetConfigFactory), avatar URL of a known account. */
    public static String forUser(String url, com.microsoft.todos.auth.UserInfo user) {
        return replace(url, serverFor(user == null ? null : user.t()));
    }

    /** Hook: profile API (built per user id). */
    public static String forUserId(String url, String userId) {
        return replace(url, serverFor(userId));
    }

    /** Hook: sign-in URLs (login page, redirect). */
    public static String forSignIn(String url) {
        return replace(url, signInServer());
    }

    /** Hook: avatar URL template in UserManager.O(userInfo, profile). */
    public static String avatarTemplate(Object userManager, com.microsoft.todos.auth.UserInfo user) {
        return forUser(PLACEHOLDER + "/avatar/%s", user);
    }

    // ---- token API -----------------------------------------------------------------------------------

    /** Hook: token API client (AuthModule), built once. */
    public static void addTokenInterceptor(yu.a0.a builder) {
        builder.a(new TokenInterceptor());
    }

    /** Hook: ApiMsaAuthServiceProvider.p(), just before the refresh request is sent on this thread. */
    public static void tokenUser(com.microsoft.todos.auth.UserInfo user) {
        if (user == null) {
            tokenUser.remove();
        } else {
            tokenUser.set(user.t());
        }
    }

    /** Refresh: the account set by tokenUser() (used once); otherwise a sign-in (code exchange). */
    static final class TokenInterceptor implements yu.w {
        @Override
        public yu.e0 a(yu.w.a chain) throws IOException {
            yu.c0 request = chain.request();
            String userId = tokenUser.get();
            tokenUser.remove();
            String url = request.l().toString();
            String target = replace(url, userId != null ? serverFor(userId) : signInServer());
            if (!target.equals(url)) {
                request = request.i().l(target).b();
            }
            return chain.a(request);
        }
    }

    // ---- sign-in screen ------------------------------------------------------------------------------

    private static int id(Context c, String name, String type) {
        return c.getResources().getIdentifier(name, type, c.getPackageName());
    }

    private static String str(Context c, String name) {
        int id = id(c, name, "string");
        return id == 0 ? name : c.getString(id);
    }

    /**
     * "https://host[:port][/path]" from what was typed (scheme optional), or null if it isn't an address.
     * Throws IllegalArgumentException("http") for http://.
     */
    static String normalize(String typed) {
        String s = typed.trim();
        String lower = s.toLowerCase(Locale.ROOT);
        if (lower.startsWith("http://")) {
            throw new IllegalArgumentException("http");
        }
        if (!lower.startsWith("https://")) {
            s = "https://" + s;
        }
        try {
            URI u = new URI(s);
            String host = u.getHost();
            if (host == null || host.isEmpty() || u.getQuery() != null || u.getFragment() != null
                    || u.getUserInfo() != null) {
                return null;
            }
            String path = u.getRawPath() == null ? "" : u.getRawPath();
            while (path.endsWith("/")) {
                path = path.substring(0, path.length() - 1);
            }
            return "https://" + host.toLowerCase(Locale.ROOT) + (u.getPort() != -1 ? ":" + u.getPort() : "") + path;
        } catch (Exception e) {
            return null;
        }
    }

    /**
     * Hook: SignInFragment.J5(email, mode), first. Checks the server field.
     *
     * @return true to continue the sign-in now; false if it was stopped (error shown) or the server is being
     *     checked (J5 is called again when the check passes)
     */
    public static boolean beforeSignIn(com.microsoft.todos.onboarding.SignInFragment fragment, String email,
                                       int mode) {
        View root = fragment.getView();
        Context c = fragment.getContext();
        if (root == null || c == null) {
            return true;
        }
        int fieldId = id(c, "server_edit_text", "id");
        EditText field = fieldId == 0 ? null : (EditText) root.findViewById(fieldId);
        if (field == null) {
            return true;
        }
        field.setError(null);
        String typed = field.getText() == null ? "" : field.getText().toString().trim();
        if (typed.isEmpty()) {
            String p = pending();
            if (mode != 0 && p != null) {
                // automatic re-login of an existing account: its own server (set by relogin())
                field.setText(p.substring("https://".length()));
                return true;
            }
            return fail(field, str(c, "server_error_empty"));
        }
        String server;
        try {
            server = normalize(typed);
        } catch (IllegalArgumentException e) {
            return fail(field, str(c, "server_error_http"));
        }
        if (server == null) {
            return fail(field, str(c, "server_error_invalid"));
        }
        if (server.equals(verified)) {
            verified = null;
            SharedPreferences p = prefs();
            if (p != null) {
                p.edit().putString(KEY_PENDING, server).commit();
            }
            return true;
        }
        View button = findView(root, c, "sign_in_button");
        if (button != null) {
            button.setEnabled(false);
        }
        new Thread(new Check(fragment, email, mode, server), TAG).start();
        return false;
    }

    private static View findView(View root, Context c, String name) {
        int id = id(c, name, "id");
        return id == 0 ? null : root.findViewById(id);
    }

    private static boolean fail(EditText field, String message) {
        field.setError(message);
        field.requestFocus();
        return false;
    }

    /** GET {server}/.well-known/todo-server and expect {"server":"todo-selfhost",...}. */
    static boolean isTodoServer(String server) {
        HttpURLConnection con = null;
        try {
            con = (HttpURLConnection) new URL(server + "/.well-known/todo-server").openConnection();
            con.setConnectTimeout(10000);
            con.setReadTimeout(10000);
            con.setInstanceFollowRedirects(false);
            if (con.getResponseCode() != 200) {
                return false;
            }
            ByteArrayOutputStream body = new ByteArrayOutputStream();
            InputStream in = con.getInputStream();
            byte[] buf = new byte[1024];
            int n;
            while ((n = in.read(buf)) > 0 && body.size() < 8192) {
                body.write(buf, 0, n);
            }
            in.close();
            return "todo-selfhost".equals(new JSONObject(body.toString("UTF-8")).optString("server"));
        } catch (Exception e) {
            Log.w(TAG, "server check failed for " + server + ": " + e);
            return false;
        } finally {
            if (con != null) {
                con.disconnect();
            }
        }
    }

    // Named classes, not nested anonymous ones (build-tools 28's d8 crashes on those).

    /** Background: check the server, then continue (or show the error) on the UI thread. */
    private static final class Check implements Runnable {
        private final com.microsoft.todos.onboarding.SignInFragment fragment;
        private final String email;
        private final int mode;
        private final String server;

        Check(com.microsoft.todos.onboarding.SignInFragment fragment, String email, int mode, String server) {
            this.fragment = fragment;
            this.email = email;
            this.mode = mode;
            this.server = server;
        }

        @Override
        public void run() {
            boolean ok = isTodoServer(server);
            View root = fragment.getView();
            Context c = fragment.getContext();
            if (root != null && c instanceof Activity) {
                ((Activity) c).runOnUiThread(new Result(fragment, email, mode, server, ok));
            }
        }
    }

    private static final class Result implements Runnable {
        private final com.microsoft.todos.onboarding.SignInFragment fragment;
        private final String email;
        private final int mode;
        private final String server;
        private final boolean ok;

        Result(com.microsoft.todos.onboarding.SignInFragment fragment, String email, int mode, String server,
               boolean ok) {
            this.fragment = fragment;
            this.email = email;
            this.mode = mode;
            this.server = server;
            this.ok = ok;
        }

        @Override
        public void run() {
            View root = fragment.getView();
            Context c = fragment.getContext();
            if (root == null || c == null) {
                return;
            }
            View button = findView(root, c, "sign_in_button");
            if (button != null) {
                button.setEnabled(true);
            }
            if (ok) {
                verified = server;
                fragment.J5(email, mode);
            } else {
                View field = findView(root, c, "server_edit_text");
                if (field instanceof EditText) {
                    fail((EditText) field, str(c, "server_error_unreachable"));
                }
            }
        }
    }
}

package in.projecttracker.app;

import android.Manifest;
import android.app.NotificationManager;
import android.content.Context;
import android.content.Intent;
import android.os.Build;
import android.provider.Settings;
import android.service.notification.StatusBarNotification;
import com.getcapacitor.JSObject;
import com.getcapacitor.PermissionState;
import com.getcapacitor.Plugin;
import com.getcapacitor.PluginCall;
import com.getcapacitor.PluginMethod;
import com.getcapacitor.annotation.CapacitorPlugin;
import com.getcapacitor.annotation.Permission;
import com.getcapacitor.annotation.PermissionCallback;
import com.google.firebase.FirebaseApp;
import com.google.firebase.messaging.FirebaseMessaging;
import java.lang.ref.WeakReference;
import java.security.SecureRandom;
import java.util.Base64;

/** What the page can ask about notifications (app/src/phone.ts, PhoneAlerts). */
@CapacitorPlugin(name = "Alerts", permissions = @Permission(strings = { Manifest.permission.POST_NOTIFICATIONS }, alias = "notify"))
public class AlertsPlugin extends Plugin {
    private static WeakReference<AlertsPlugin> live = new WeakReference<>(null);

    @Override public void load() { live = new WeakReference<>(this); PushService.front = true; opened(getActivity().getIntent()); }
    @Override protected void handleOnResume() { PushService.front = true; }
    @Override protected void handleOnPause() { PushService.front = false; }
    @Override protected void handleOnDestroy() { PushService.front = false; }
    @Override protected void handleOnNewIntent(Intent intent) { opened(intent); }

    /** A press on a notification. Kept until the page listens, because it may only be starting. */
    private void opened(Intent intent) {
        String link = intent == null ? null : intent.getStringExtra(PushService.LINK);
        if (link == null || (intent.getFlags() & Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY) != 0) return;
        intent.removeExtra(PushService.LINK);
        notifyListeners("open", new JSObject().put("link", PushService.inside(link)), true);
    }

    static void came() {
        AlertsPlugin p = live.get();
        if (p != null) p.notifyListeners("came", new JSObject());
    }

    private void answer(PluginCall call) {
        String is;
        if (PushService.manager(getContext()).areNotificationsEnabled()) is = "granted";
        else if (Build.VERSION.SDK_INT >= 33 && getPermissionState("notify") != PermissionState.DENIED && getPermissionState("notify") != PermissionState.GRANTED) is = "default";
        else is = "denied";
        call.resolve(new JSObject().put("permission", is));
    }

    @PluginMethod public void state(PluginCall call) { answer(call); }

    @PluginMethod
    public void ask(PluginCall call) {
        if (Build.VERSION.SDK_INT >= 33 && getPermissionState("notify") != PermissionState.GRANTED) requestPermissionForAlias("notify", call, "asked");
        else answer(call);
    }

    @PermissionCallback private void asked(PluginCall call) { answer(call); }

    @PluginMethod
    public void register(PluginCall call) {
        // Which Firebase project to use comes from our own server, so it isn't built into the app. Kept for when the app is started by a notification.
        String project = call.getString("project"), app = call.getString("appId"), api = call.getString("apiKey"), sender = call.getString("sender");
        if (project == null || app == null || api == null || sender == null) { call.reject("Notifications aren't set up yet."); return; }
        getContext().getSharedPreferences(PushService.STORE, Context.MODE_PRIVATE).edit().putString("project", project).putString("appId", app).putString("apiKey", api).putString("sender", sender).apply();
        TrackerApp.start(getContext());
        FirebaseMessaging.getInstance().getToken().addOnCompleteListener(t -> {
            if (!t.isSuccessful()) { call.reject("Google couldn't be reached. Check your connection."); return; }
            android.content.SharedPreferences store = getContext().getSharedPreferences(PushService.STORE, Context.MODE_PRIVATE);
            String key = store.getString(PushService.KEY, null);
            if (key == null) {
                byte[] b = new byte[32];
                new SecureRandom().nextBytes(b);
                key = Base64.getUrlEncoder().withoutPadding().encodeToString(b);
                store.edit().putString(PushService.KEY, key).apply();
            }
            call.resolve(new JSObject().put("token", t.getResult()).put("key", key));
        });
    }

    /** Signed out or switched off: without the key nothing can be read or shown any more, whatever still arrives. */
    @PluginMethod
    public void forget(PluginCall call) {
        getContext().getSharedPreferences(PushService.STORE, Context.MODE_PRIVATE).edit().remove(PushService.KEY).apply();
        PushService.manager(getContext()).cancelAll();
        if (!FirebaseApp.getApps(getContext()).isEmpty()) FirebaseMessaging.getInstance().deleteToken();
        call.resolve();
    }

    @PluginMethod
    public void clear(PluginCall call) {
        NotificationManager m = PushService.manager(getContext());
        String link = call.getString("link");
        if (link == null) m.cancelAll();
        else for (StatusBarNotification s : m.getActiveNotifications())
            if (link.equals(s.getNotification().extras.getString(PushService.LINK))) m.cancel(s.getTag(), s.getId());
        call.resolve();
    }

    @PluginMethod
    public void openSettings(PluginCall call) {
        getActivity().startActivity(new Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, getContext().getPackageName()));
        call.resolve();
    }
}

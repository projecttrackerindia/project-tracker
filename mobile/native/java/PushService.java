package in.projecttracker.app;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.ContentResolver;
import android.content.Context;
import android.content.Intent;
import android.media.AudioAttributes;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.util.Log;
import androidx.core.app.NotificationCompat;
import androidx.core.app.RemoteInput;
import com.google.firebase.messaging.FirebaseMessagingService;
import com.google.firebase.messaging.RemoteMessage;
import java.util.Base64;
import org.json.JSONArray;
import org.json.JSONObject;

/** Receives a notification, also while the app is closed, opens it with this phone's own key and shows it. */
public class PushService extends FirebaseMessagingService {
    static final String LINK = "link";
    static final String STORE = "alerts";
    static final String KEY = "key";
    /** The app is on the screen: it shows and sounds by itself. */
    static volatile boolean front = false;

    @Override
    public void onMessageReceived(RemoteMessage message) {
        String key = getSharedPreferences(STORE, MODE_PRIVATE).getString(KEY, null);
        String sealed = message.getData().get("e");
        if (key == null || sealed == null) return; // notifications are off on this phone
        try {
            JSONObject n = new JSONObject(Sealed.open(sealed, Base64.getUrlDecoder().decode(key)));
            boolean test = "test".equals(n.optString("kind"));
            if (test || !front) show(this, n);
            if (test) AlertsPlugin.came();
        } catch (Exception e) {
            Log.w("PushService", "A notification could not be opened: " + e.getClass().getSimpleName());
        }
    }

    static NotificationManager manager(Context c) { return (NotificationManager) c.getSystemService(Context.NOTIFICATION_SERVICE); }

    /** Each kind can be changed or silenced in the phone's own settings. A channel's sound can't be changed later, so a new one needs a new id. */
    private static String channel(Context c, String group) {
        int name, sound, weight = NotificationManager.IMPORTANCE_HIGH;
        switch (group) {
            case "messages": name = R.string.alerts_messages; sound = R.raw.message; break;
            case "mentions": name = R.string.alerts_mentions; sound = R.raw.mention; break;
            case "calls": name = R.string.alerts_calls; sound = R.raw.ring; break;
            case "tasks": name = R.string.alerts_tasks; sound = R.raw.task; break;
            case "time": name = R.string.alerts_time; sound = R.raw.task; weight = NotificationManager.IMPORTANCE_DEFAULT; break;
            case "leave": name = R.string.alerts_leave; sound = R.raw.task; break;
            default: group = "other"; name = R.string.alerts_other; sound = R.raw.task; weight = NotificationManager.IMPORTANCE_DEFAULT;
        }
        String id = group + "-1";
        NotificationChannel ch = new NotificationChannel(id, c.getString(name), weight);
        boolean call = group.equals("calls");
        ch.setSound(Uri.parse(ContentResolver.SCHEME_ANDROID_RESOURCE + "://" + c.getPackageName() + "/" + sound), new AudioAttributes.Builder()
            .setUsage(call ? AudioAttributes.USAGE_NOTIFICATION_RINGTONE : AudioAttributes.USAGE_NOTIFICATION).setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION).build());
        ch.enableVibration(true);
        manager(c).createNotificationChannel(ch);
        return id;
    }

    /** Only addresses inside this app. */
    static String inside(String link) { return link != null && link.matches("/(?![/\\\\]).*|/") ? link : "/"; }

    /** The address is also the intent's data, or Android would treat two notifications as the same one. */
    private static PendingIntent opens(Context c, String link, String tag) {
        Intent open = new Intent(c, MainActivity.class).setAction("in.projecttracker.app.OPEN").setData(Uri.fromParts("pt", link, tag)).putExtra(LINK, link)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
        return PendingIntent.getActivity(c, 0, open, PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
    }

    /** Buttons that came with a key. On a locked phone Android asks to unlock it first. */
    private static void buttons(Context c, NotificationCompat.Builder b, JSONArray acts, String title, String link, String tag, String group) {
        for (int i = 0; acts != null && i < Math.min(2, acts.length()); i++) {
            JSONObject a = acts.optJSONObject(i);
            String key = a == null ? "" : a.optString("k");
            if (key.isEmpty()) continue;
            boolean reply = "reply".equals(a.optString("a"));
            Intent press = new Intent(c, PressReceiver.class).setAction("in.projecttracker.app.PRESS").setData(Uri.fromParts("pt", key, null)).putExtra(PressReceiver.KEY, key)
                .putExtra(PressReceiver.TITLE, title).putExtra(PressReceiver.TAG, tag).putExtra(PressReceiver.GROUP, group).putExtra(LINK, link);
            // Android writes the typed words into the intent, so only that one may be changed. It names our own receiver, so nobody else can get it.
            int may = !reply ? PendingIntent.FLAG_IMMUTABLE : Build.VERSION.SDK_INT >= 31 ? PendingIntent.FLAG_MUTABLE : 0;
            NotificationCompat.Action.Builder act = new NotificationCompat.Action.Builder(0, a.optString("t"), PendingIntent.getBroadcast(c, 0, press, may | PendingIntent.FLAG_UPDATE_CURRENT)).setAuthenticationRequired(true);
            if (reply) act.addRemoteInput(new RemoteInput.Builder(PressReceiver.TEXT).setLabel(c.getString(R.string.press_reply)).build()).setAllowGeneratedReplies(false);
            b.addAction(act.build());
        }
    }

    /** Takes the place of a notification whose button was pressed. Good news goes by itself, a problem stays until it is read. */
    static void answered(Context c, String title, String body, String link, String tag, String group, boolean good) {
        NotificationCompat.Builder b = new NotificationCompat.Builder(c, channel(c, group == null ? "other" : group)).setSmallIcon(R.drawable.ic_stat_notify).setColor(0xFF7B4FE8)
            .setContentTitle(title).setContentText(body).setContentIntent(opens(c, link, tag)).setAutoCancel(true).setSilent(true).setOnlyAlertOnce(true);
        if (good) b.setTimeoutAfter(4000);
        manager(c).notify(tag, 0, b.build());
    }

    static void show(Context c, JSONObject n) {
        String group = n.optString("group", "other"), title = n.optString("title"), body = n.optString("body"), link = inside(n.optString("link")), tag = n.optString("tag", "pt");
        boolean call = group.equals("calls");
        Bundle about = new Bundle();
        about.putString(LINK, link);
        NotificationCompat.Builder b = new NotificationCompat.Builder(c, channel(c, group)).setSmallIcon(R.drawable.ic_stat_notify).setColor(0xFF7B4FE8)
            .setContentTitle(title.isEmpty() ? c.getString(R.string.alerts_new) : title).setContentText(body).setStyle(new NotificationCompat.BigTextStyle().bigText(body))
            .setContentIntent(opens(c, link, tag)).setAutoCancel(true).addExtras(about)
            .setCategory(call ? NotificationCompat.CATEGORY_CALL : group.equals("messages") || group.equals("mentions") ? NotificationCompat.CATEGORY_MESSAGE : NotificationCompat.CATEGORY_REMINDER);
        buttons(c, b, n.optJSONArray("acts"), title, link, tag, group);
        if (call) b.setTimeoutAfter(45_000);
        Notification made = b.build();
        if (call) made.flags |= Notification.FLAG_INSISTENT; // rings until it is answered, put away or over
        manager(c).notify(tag, 0, made);
    }
}

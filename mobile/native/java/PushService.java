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
import android.os.Bundle;
import android.util.Log;
import androidx.core.app.NotificationCompat;
import com.google.firebase.messaging.FirebaseMessagingService;
import com.google.firebase.messaging.RemoteMessage;
import java.util.Base64;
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

    static void show(Context c, JSONObject n) {
        String group = n.optString("group", "other"), title = n.optString("title"), body = n.optString("body"), link = inside(n.optString("link")), tag = n.optString("tag", "pt");
        boolean call = group.equals("calls");
        // The address is also the intent's data, or Android would treat two notifications as the same one.
        Intent open = new Intent(c, MainActivity.class).setAction("in.projecttracker.app.OPEN").setData(Uri.fromParts("pt", link, tag)).putExtra(LINK, link)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
        Bundle about = new Bundle();
        about.putString(LINK, link);
        NotificationCompat.Builder b = new NotificationCompat.Builder(c, channel(c, group)).setSmallIcon(R.drawable.ic_stat_notify).setColor(0xFF7B4FE8)
            .setContentTitle(title.isEmpty() ? c.getString(R.string.alerts_new) : title).setContentText(body).setStyle(new NotificationCompat.BigTextStyle().bigText(body))
            .setContentIntent(PendingIntent.getActivity(c, 0, open, PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT)).setAutoCancel(true).addExtras(about)
            .setCategory(call ? NotificationCompat.CATEGORY_CALL : group.equals("messages") || group.equals("mentions") ? NotificationCompat.CATEGORY_MESSAGE : NotificationCompat.CATEGORY_REMINDER);
        if (call) b.setTimeoutAfter(45_000);
        Notification made = b.build();
        if (call) made.flags |= Notification.FLAG_INSISTENT; // rings until it is answered, put away or over
        manager(c).notify(tag, 0, made);
    }
}

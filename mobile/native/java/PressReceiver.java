package in.projecttracker.app;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.os.Bundle;
import android.util.Log;
import androidx.core.app.RemoteInput;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.Scanner;
import org.json.JSONObject;

/**
 * A button under a notification: approve, reply, mark done, save the hours. The key it sends was made for this phone and this one thing; the
 * server checks this phone's sign-in and the person's role again before anything happens.
 */
public class PressReceiver extends BroadcastReceiver {
    static final String KEY = "k", TEXT = "text", TITLE = "title", TAG = "tag", GROUP = "group";
    private static final String SERVER = "https://app.projecttracker.in/api/press";

    @Override
    public void onReceive(Context c, Intent i) {
        String key = i.getStringExtra(KEY), title = i.getStringExtra(TITLE), tag = i.getStringExtra(TAG), group = i.getStringExtra(GROUP), link = PushService.inside(i.getStringExtra(PushService.LINK));
        Bundle typed = RemoteInput.getResultsFromIntent(i);
        CharSequence text = typed == null ? null : typed.getCharSequence(TEXT);
        if (key == null || tag == null) return;
        PendingResult wait = goAsync();
        new Thread(() -> {
            String says = null, problem = "No connection. Press to open the app.";
            try {
                JSONObject answer = new JSONObject();
                int status = send(new JSONObject().put("k", key).put("text", text == null ? JSONObject.NULL : text.toString()).toString(), answer);
                if (status < 300) says = answer.optString("says", "Done"); else problem = answer.optString("detail", "Press to open the app.");
            } catch (Exception e) {
                Log.w("PressReceiver", "A button wasn't carried out: " + e.getClass().getSimpleName());
            }
            // What was pressed is answered in the same place. It also ends the little wheel Android turns after a reply.
            PushService.answered(c, says != null ? says : c.getString(R.string.press_failed), says != null ? title : problem, link, tag, group, says != null);
            wait.finish();
        }).start();
    }

    private static int send(String body, JSONObject answer) throws Exception {
        HttpURLConnection h = (HttpURLConnection) new URL(SERVER).openConnection();
        try {
            // Android gives a receiver about ten seconds.
            h.setConnectTimeout(4000); h.setReadTimeout(5000); h.setInstanceFollowRedirects(false);
            h.setRequestMethod("POST"); h.setRequestProperty("Content-Type", "application/json"); h.setDoOutput(true);
            try (OutputStream o = h.getOutputStream()) { o.write(body.getBytes(StandardCharsets.UTF_8)); }
            int status = h.getResponseCode();
            try (InputStream in = status < 400 ? h.getInputStream() : h.getErrorStream()) {
                if (in != null) try (Scanner s = new Scanner(in, "UTF-8").useDelimiter("\\A")) {
                    if (s.hasNext()) { JSONObject got = new JSONObject(s.next()); for (String k : new String[] { "says", "detail" }) if (!got.isNull(k)) answer.put(k, got.getString(k)); }
                }
            }
            return status;
        } finally { h.disconnect(); }
    }
}

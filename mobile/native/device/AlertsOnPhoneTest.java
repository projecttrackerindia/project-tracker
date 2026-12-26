package in.projecttracker.app;

import static org.junit.Assert.assertEquals;

import android.content.Context;
import androidx.test.ext.junit.runners.AndroidJUnit4;
import androidx.test.platform.app.InstrumentationRegistry;
import org.json.JSONObject;
import org.junit.Test;
import org.junit.runner.RunWith;

/** Runs on a real or simulated phone (look-android.sh): leaves three notifications for the picture. */
@RunWith(AndroidJUnit4.class)
public class AlertsOnPhoneTest {
    private static JSONObject note(String group, String title, String body, String link, String tag) throws Exception {
        return new JSONObject().put("group", group).put("title", title).put("body", body).put("link", link).put("tag", tag);
    }

    @Test
    public void showsThemAndReplacesTheSameChat() throws Exception {
        Context c = InstrumentationRegistry.getInstrumentation().getTargetContext();
        PushService.manager(c).cancelAll();
        PushService.show(c, note("messages", "Nadia sent a message", "", "/messages?c=1", "/messages?c=1"));
        PushService.show(c, note("messages", "Nadia sent 2 messages", "", "/messages?c=1", "/messages?c=1").put("acts", new org.json.JSONArray().put(new JSONObject().put("a", "reply").put("t", "Reply").put("d", 4).put("k", "key-2"))));
        PushService.show(c, note("leave", "Arjun asked for time off", "", "/leave", "b"));
        PushService.show(c, note("tasks", "Meera gave you a task", "Write the release notes · due Mon 28 Dec", "/tasks/1", "c").put("acts", new org.json.JSONArray().put(new JSONObject().put("a", "done").put("t", "Mark done").put("d", 3).put("k", "key-1"))));
        Thread.sleep(1500);
        // Android adds a heading of its own when there are several; only ours are counted. The chat is there once, with the newer text.
        java.util.List<String> ours = new java.util.ArrayList<>();
        for (android.service.notification.StatusBarNotification n : PushService.manager(c).getActiveNotifications())
            if (n.getNotification().extras.getString(PushService.LINK) != null) ours.add(n.getTag() + "=" + n.getNotification().extras.getCharSequence("android.title"));
        java.util.Collections.sort(ours);
        for (android.service.notification.StatusBarNotification n : PushService.manager(c).getActiveNotifications()) {
            if (n.getNotification().extras.getString(PushService.LINK) == null) continue;
            android.app.Notification.Action[] acts = n.getNotification().actions;
            String want = "c".equals(n.getTag()) ? "Mark done" : "b".equals(n.getTag()) ? "" : "Reply";
            assertEquals(want, acts == null ? "" : acts[0].title.toString());
            if (want.equals("Reply")) assertEquals("text", acts[0].getRemoteInputs()[0].getResultKey());
        }
        assertEquals("[/messages?c=1=Nadia sent 2 messages, b=Arjun asked for time off, c=Meera gave you a task]", ours.toString());
    }
}

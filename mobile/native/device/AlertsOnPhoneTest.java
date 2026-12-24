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
        PushService.show(c, note("messages", "Nadia sent 2 messages", "", "/messages?c=1", "/messages?c=1"));
        PushService.show(c, note("leave", "Arjun asked for time off", "", "/leave", "b"));
        PushService.show(c, note("tasks", "Meera gave you a task", "Write the release notes · due Mon 28 Dec", "/tasks/1", "c"));
        Thread.sleep(1500);
        assertEquals(3, java.util.Arrays.stream(PushService.manager(c).getActiveNotifications()).filter(s -> s.getId() == 0 && s.getTag() != null && !s.getTag().startsWith("ranker")).count());
    }
}

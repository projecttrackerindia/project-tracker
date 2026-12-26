package in.projecttracker.app;

import android.app.Application;
import android.content.Context;
import android.content.SharedPreferences;
import com.google.firebase.FirebaseApp;
import com.google.firebase.FirebaseOptions;

/** Starts Firebase with what our server gave this phone. Before someone turns notifications on, nothing of it runs. */
public class TrackerApp extends Application {
    @Override
    public void onCreate() {
        super.onCreate();
        start(this);
    }

    static synchronized void start(Context c) {
        SharedPreferences s = c.getSharedPreferences(PushService.STORE, MODE_PRIVATE);
        String app = s.getString("appId", null);
        if (app == null) return;
        FirebaseOptions want = new FirebaseOptions.Builder().setProjectId(s.getString("project", "")).setApplicationId(app).setApiKey(s.getString("apiKey", "")).setGcmSenderId(s.getString("sender", "")).build();
        for (FirebaseApp a : FirebaseApp.getApps(c)) {
            if (a.getOptions().equals(want)) return;
            a.delete();
        }
        FirebaseApp.initializeApp(c.getApplicationContext(), want);
    }
}

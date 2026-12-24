package in.projecttracker.app;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertThrows;

import java.security.GeneralSecurityException;
import org.junit.Test;

/** The same example is in the server's PhonePushTests, so both sides stay able to understand each other. */
public class SealedTest {
    private static final String BOX = "ZGVmZ2hpamtsbW5vMzmqDw2FM7wEQBGJvgwL3S-ndXnqC5YWh6jDPdtTOsYdyz2-agpg5pEZKJgenlxaXUB4";
    private static byte[] key() { byte[] k = new byte[32]; for (int i = 0; i < 32; i++) k[i] = (byte) i; return k; }

    @Test public void opensWhatTheServerSealed() throws Exception { assertEquals("{\"title\":\"Nadia messaged you 🎉\"}", Sealed.open(BOX, key())); }

    @Test public void refusesAnythingElse() {
        byte[] other = key(); other[0] = 9;
        assertThrows(GeneralSecurityException.class, () -> Sealed.open(BOX, other));
        assertThrows(GeneralSecurityException.class, () -> Sealed.open("B" + BOX.substring(1), key()));
        assertThrows(GeneralSecurityException.class, () -> Sealed.open("AAAA", key()));
    }

    @Test public void staysInsideTheApp() {
        assertEquals("/messages?c=1", PushService.inside("/messages?c=1"));
        for (String bad : new String[] { "https://x.example", "//x.example", "/\\x.example", "", null }) assertEquals("/", PushService.inside(bad));
    }
}

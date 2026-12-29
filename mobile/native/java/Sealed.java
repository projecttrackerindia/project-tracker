package in.projecttracker.app;

import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.util.Arrays;
import java.util.Base64;
import javax.crypto.Cipher;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/** Opens what the server sealed for this one phone (PhonePush.Seal): nonce (12), text, tag (16), AES-256-GCM. */
final class Sealed {
    private static final byte[] AAD = "pt-phone-1".getBytes(StandardCharsets.US_ASCII);

    private Sealed() {}

    static String open(String sealed, byte[] key) throws GeneralSecurityException {
        byte[] b = Base64.getUrlDecoder().decode(sealed);
        if (b.length < 28) throw new GeneralSecurityException("too short");
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.DECRYPT_MODE, new SecretKeySpec(key, "AES"), new GCMParameterSpec(128, Arrays.copyOf(b, 12)));
        c.updateAAD(AAD);
        return new String(c.doFinal(b, 12, b.length - 12), StandardCharsets.UTF_8);
    }
}

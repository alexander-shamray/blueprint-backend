package blueprint.phonesignin;

import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.security.SecureRandom;
import java.util.HexFormat;

/** A code's draw and its hash; the session keeps the hash and a salt, and the code itself is kept nowhere. */
final class Codes {
    private static final SecureRandom RANDOM = new SecureRandom();
    private static final HexFormat HEX = HexFormat.of();

    private Codes() {
    }

    /** A code of the given number of decimal digits, each drawn uniformly. */
    static String draw(int length) {
        StringBuilder code = new StringBuilder(length);
        for (int i = 0; i < length; i++)
            code.append(RANDOM.nextInt(10));

        return code.toString();
    }

    /** A fresh salt, so two sessions holding one code hold different hashes. */
    static String salt() {
        byte[] salt = new byte[16];
        RANDOM.nextBytes(salt);

        return HEX.formatHex(salt);
    }

    static String hash(String code, String salt) {
        return HEX.formatHex(digest(salt + ":" + code));
    }

    /** The typed code against the kept hash, compared in constant time. */
    static boolean matches(String typed, String salt, String hash) {
        if (typed == null || salt == null || hash == null)
            return false;

        return MessageDigest.isEqual(
            digest(salt + ":" + typed.strip()),
            HEX.parseHex(hash));
    }

    private static byte[] digest(String text) {
        try {
            return MessageDigest.getInstance("SHA-256").digest(text.getBytes(StandardCharsets.UTF_8));
        } catch (NoSuchAlgorithmException e) {
            throw new IllegalStateException("Every Java platform provides SHA-256.", e);
        }
    }
}

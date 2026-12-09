package blueprint.phonesignin;

import java.nio.charset.StandardCharsets;
import java.security.InvalidKeyException;
import java.security.NoSuchAlgorithmException;
import java.time.Instant;
import java.util.HexFormat;
import java.util.List;
import java.util.Map;
import javax.crypto.Mac;
import javax.crypto.SecretKey;

/**
 * The three send counters of ADR-301, in a store the cluster shares, each under an HMAC of what it counts so no
 * number or address is a key. The store has no atomic increment, so sends in flight together can pass a limit by
 * their number: a cost and abuse bound, not a quota.
 */
final class Limits {

    /** The part of Keycloak's single-use object store this uses, so a test can hand it a map. */
    interface Store {
        Map<String, String> get(String key);

        void put(String key, long lifespanSeconds, Map<String, String> notes);

        boolean putIfAbsent(String key, long lifespanSeconds);
    }

    private static final String COUNT = "count";
    private static final String UNTIL = "until";

    private final Store store;
    private final SecretKey key;
    private final String realm;

    Limits(Store store, SecretKey key, String realm) {
        this.store = store;
        this.key = key;
        this.realm = realm;
    }

    /**
     * Counts one send to the number from the address, or none where any counter is at its limit; true when
     * counted. Which counter refused is not returned, so no page can say.
     */
    boolean admit(String number, String address, Settings settings, Instant now) {
        List<Counter> counters = List.of(
            new Counter("phone-sign-in:n:" + mac("n", number), settings.numberSends()),
            new Counter("phone-sign-in:a:" + mac("a", address), settings.addressSends()),
            new Counter("phone-sign-in:r:" + mac("r", ""), settings.realmSends()));

        long epoch = now.getEpochSecond();
        for (Counter counter : counters) {
            if (count(counter.key(), epoch)[0] >= counter.limit())
                return false;
        }

        for (Counter counter : counters) {
            long[] current = count(counter.key(), epoch);
            long until = current[0] == 0 ? epoch + Settings.WINDOW.toSeconds() : current[1];
            store.put(
                counter.key(),
                Math.max(1, until - epoch),
                Map.of(COUNT, Long.toString(current[0] + 1), UNTIL, Long.toString(until)));
        }

        return true;
    }

    /** A lock on a new number's account, held until it expires so two first sign-ins make one account. */
    boolean lockCreation(String number) {
        return store.putIfAbsent("phone-sign-in:l:" + mac("l", number), 10);
    }

    /**
     * Takes one of a code's attempts, each a slot put only if absent, which the store does atomically: requests
     * racing on one session compare no more codes than the limit, as a count in the session would let them.
     */
    boolean takeAttempt(String salt, int attempts, long lifespanSeconds) {
        for (int slot = 1; slot <= attempts; slot++) {
            if (store.putIfAbsent("phone-sign-in:t:" + mac("t", salt) + ":" + slot, lifespanSeconds))
                return true;
        }

        return false;
    }

    /** The count in the window and the window's end; a window past its end counts nothing. */
    private long[] count(String key, long epoch) {
        Map<String, String> notes = store.get(key);
        if (notes == null)
            return new long[] {0, 0};

        try {
            long until = Long.parseLong(notes.getOrDefault(UNTIL, "0"));
            if (until <= epoch)
                return new long[] {0, 0};

            return new long[] {Long.parseLong(notes.getOrDefault(COUNT, "0")), until};
        } catch (NumberFormatException e) {
            return new long[] {0, 0};
        }
    }

    private String mac(String kind, String value) {
        try {
            Mac mac = Mac.getInstance(key.getAlgorithm());
            mac.init(key);

            return HexFormat.of().formatHex(
                mac.doFinal((realm + "\n" + kind + "\n" + value).getBytes(StandardCharsets.UTF_8)));
        } catch (NoSuchAlgorithmException | InvalidKeyException e) {
            throw new IllegalStateException("The realm's HMAC key cannot key " + key.getAlgorithm() + ".", e);
        }
    }

    private record Counter(String key, int limit) {
    }
}

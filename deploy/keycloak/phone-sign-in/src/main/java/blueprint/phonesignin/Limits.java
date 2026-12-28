package blueprint.phonesignin;

import java.net.InetAddress;
import java.net.UnknownHostException;
import java.nio.charset.StandardCharsets;
import java.security.InvalidKeyException;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.time.Instant;
import java.util.HexFormat;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import javax.crypto.Mac;
import javax.crypto.SecretKey;

/**
 * The three send counters of ADR-303 and ADR-421's day of typed codes, in a store the cluster shares, each under an
 * HMAC of what it counts. A count is the slots taken in its window, each put only if absent, so sends in flight
 * together stay inside the limit.
 */
final class Limits {

    /**
     * The part of Keycloak's single-use object store this uses, so a test can hand it a map. Both act at once,
     * where the store's own put waits for the request's transaction to commit, after the send.
     */
    interface Store {
        boolean contains(String key);

        boolean putIfAbsent(String key, long lifespanSeconds);
    }

    /** Twice the window, so a node whose clock is behind still finds the slots of the window it counts in. */
    private static final long SLOT_LIFESPAN = 2 * Settings.WINDOW.toSeconds();

    /** Twice the day, for the same reason. */
    private static final long ATTEMPT_SLOT_LIFESPAN = 2 * Settings.ATTEMPT_WINDOW.toSeconds();

    /**
     * An IPv6 address without its brackets and zone. InetAddress parses or refuses a name that opens with
     * hexadecimal digits and a colon, and never looks one up.
     */
    private static final Pattern IPV6 = Pattern.compile("\\[?([0-9a-fA-F]*:[0-9a-fA-F:.]*)(?:%[^\\]]*)?]?");

    /** An end in epoch seconds and an HMAC-SHA256 in hexadecimal. */
    private static final Pattern BROWSER_PROOF = Pattern.compile("[1-9][0-9]{0,10}\\.[0-9a-f]{64}");

    /** The bytes of an IPv6 address that name its client's /64. */
    private static final int PREFIX_BYTES = 8;

    private final Store store;
    private final SecretKey key;
    private final String realm;

    Limits(Store store, SecretKey key, String realm) {
        this.store = store;
        this.key = key;
        this.realm = realm;
    }

    /**
     * Counts one send, or none where a counter is at its limit; true when counted, and never which one refused.
     * A send that loses a last slot to one in flight keeps those it took: hence the address first, the realm last.
     *
     * @param known whether the browser signed in with this number before, which has a count of its own (ADR-421)
     */
    boolean admit(String number, boolean known, String address, Settings settings, Instant now) {
        long window = now.getEpochSecond() / Settings.WINDOW.toSeconds();
        List<Counter> counters = List.of(
            new Counter("phone-sign-in:a:" + mac("a", client(address)) + ":" + window, settings.addressSends()),
            new Counter(numberKey(known ? "nk" : "n", number) + ":" + window, settings.numberSends()),
            new Counter("phone-sign-in:r:" + mac("r", "") + ":" + window, settings.realmSends()));

        for (Counter counter : counters) {
            if (taken(counter.key(), counter.limit()))
                return false;
        }

        for (Counter counter : counters) {
            if (!takeSlot(counter.key(), firstFree(counter), counter.limit(), SLOT_LIFESPAN))
                return false;
        }

        return true;
    }

    /** A lock on a new number's account, held until it expires so two first sign-ins make one account. */
    boolean lockCreation(String number) {
        return store.putIfAbsent("phone-sign-in:l:" + mac("l", number), 10);
    }

    /**
     * Takes one of a code's attempts: requests racing on one session compare no more codes than the limit, as a
     * count in the session would let them.
     */
    boolean takeAttempt(String salt, int attempts, long lifespanSeconds) {
        return takeSlot("phone-sign-in:t:" + mac("t", salt), 1, attempts, lifespanSeconds);
    }

    /** Whether a code typed for this number would still be compared today, which a send asks before it is paid for. */
    boolean attemptsLeft(String number, boolean known, Settings settings, Instant now) {
        return !taken(dayOf(number, known, settings, now).key(), settings.numberAttempts());
    }

    /**
     * Takes one of the number's typed codes of the day, whatever code it is typed against: a limit per code alone
     * lets a new code buy new guesses for good (ADR-421).
     */
    boolean takeNumberAttempt(String number, boolean known, Settings settings, Instant now) {
        Counter day = dayOf(number, known, settings, now);

        return takeSlot(day.key(), firstFree(day), day.limit(), ATTEMPT_SLOT_LIFESPAN);
    }

    private Counter dayOf(String number, boolean known, Settings settings, Instant now) {
        long day = now.getEpochSecond() / Settings.ATTEMPT_WINDOW.toSeconds();

        return new Counter(numberKey(known ? "dk" : "d", number) + ":" + day, settings.numberAttempts());
    }

    private String numberKey(String kind, String number) {
        return "phone-sign-in:" + kind + ":" + mac(kind, number);
    }

    /** What a browser keeps to show that it signed in with this number, which it does not name (ADR-421). */
    String browserProof(String number, Instant until) {
        long seconds = until.getEpochSecond();

        return seconds + "." + mac("b", number + "\n" + seconds);
    }

    /** Whether a browser's proof is this realm's, for this number and not past its end. */
    boolean isKnownBrowser(String proof, String number, Instant now) {
        if (proof == null || !BROWSER_PROOF.matcher(proof).matches())
            return false;

        long seconds = Long.parseLong(proof.substring(0, proof.indexOf('.')));

        return now.getEpochSecond() < seconds && MessageDigest.isEqual(
            proof.getBytes(StandardCharsets.UTF_8),
            browserProof(number, Instant.ofEpochSecond(seconds)).getBytes(StandardCharsets.UTF_8));
    }

    /**
     * The client an address is counted as: an IPv6 one's /64, whose every address its holder can take, and an
     * IPv4-mapped one's IPv4 address, as the gateway's limits count them (§10.3).
     */
    private static String client(String address) {
        Matcher ipv6 = IPV6.matcher(address);
        if (!ipv6.matches())
            return address;

        try {
            InetAddress parsed = InetAddress.getByName(ipv6.group(1));
            byte[] bytes = parsed.getAddress();

            return bytes.length == 4
                ? parsed.getHostAddress()
                : HexFormat.of().formatHex(bytes, 0, PREFIX_BYTES) + "/64";
        } catch (UnknownHostException e) {
            return address;
        }
    }

    private boolean takeSlot(String key, int from, int limit, long lifespanSeconds) {
        for (int slot = from; slot <= limit; slot++) {
            if (store.putIfAbsent(key + ":" + slot, lifespanSeconds))
                return true;
        }

        return false;
    }

    /**
     * The first free slot, or the last one, by halving, as a walk would read the realm's hundreds at each send.
     * Slots are taken in order and none is given back, so every slot below a taken one is taken.
     */
    private int firstFree(Counter counter) {
        int low = 1;
        int high = counter.limit();
        while (low < high) {
            int middle = low + (high - low) / 2;
            if (taken(counter.key(), middle))
                low = middle + 1;
            else
                high = middle;
        }

        return low;
    }

    private boolean taken(String key, int slot) {
        return store.contains(key + ":" + slot);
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

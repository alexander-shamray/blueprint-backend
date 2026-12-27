package blueprint.phonesignin;

import java.net.InetAddress;
import java.net.UnknownHostException;
import java.nio.charset.StandardCharsets;
import java.security.InvalidKeyException;
import java.security.NoSuchAlgorithmException;
import java.time.Instant;
import java.util.HexFormat;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import javax.crypto.Mac;
import javax.crypto.SecretKey;

/**
 * The three send counters of ADR-303, in a store the cluster shares, each under an HMAC of what it counts. A count
 * is the slots taken in its window, each put only if absent, so sends in flight together stay inside the limit.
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

    /**
     * An IPv6 address without its brackets and zone. InetAddress parses or refuses a name that opens with
     * hexadecimal digits and a colon, and never looks one up.
     */
    private static final Pattern IPV6 = Pattern.compile("\\[?([0-9a-fA-F]*:[0-9a-fA-F:.]*)(?:%[^\\]]*)?]?");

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
     */
    boolean admit(String number, String address, Settings settings, Instant now) {
        long window = now.getEpochSecond() / Settings.WINDOW.toSeconds();
        List<Counter> counters = List.of(
            new Counter("phone-sign-in:a:" + mac("a", client(address)) + ":" + window, settings.addressSends()),
            new Counter("phone-sign-in:n:" + mac("n", number) + ":" + window, settings.numberSends()),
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

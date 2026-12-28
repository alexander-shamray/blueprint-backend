package blueprint.phonesignin;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.time.Duration;
import java.time.Instant;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.function.IntPredicate;
import javax.crypto.spec.SecretKeySpec;
import org.junit.jupiter.api.Test;

class LimitsTest {

    private static final Instant NOW = Instant.parse("2026-12-10T08:00:00Z");

    /** Keycloak's store as a map of lifespans, each operation atomic and as slow as a clustered cache's. */
    private static final class MapStore implements Limits.Store {
        final Map<String, Long> lifespans = new ConcurrentHashMap<>();
        volatile long delayMillis;

        @Override
        public boolean contains(String key) {
            delay();

            return lifespans.containsKey(key);
        }

        @Override
        public boolean putIfAbsent(String key, long lifespanSeconds) {
            delay();

            return lifespans.putIfAbsent(key, lifespanSeconds) == null;
        }

        private void delay() {
            if (delayMillis == 0)
                return;

            try {
                Thread.sleep(delayMillis);
            } catch (InterruptedException e) {
                throw new IllegalStateException(e);
            }
        }
    }

    private final MapStore store = new MapStore();
    private final Limits limits = new Limits(store, new SecretKeySpec(new byte[32], "HmacSHA256"), "realm-id");
    private final Settings settings = Settings.read(Map.<String, String>of()::get, false);

    @Test
    void a_number_is_sent_five_codes_an_hour_and_the_sixth_is_refused() {
        for (int i = 0; i < 5; i++)
            assertTrue(limits.admit("+99900000001", false, "10.0.0." + i, settings, NOW.plusSeconds(i)));

        assertFalse(limits.admit("+99900000001", false, "10.0.0.9", settings, NOW.plusSeconds(10)));
    }

    @Test
    void an_address_asks_for_twenty_codes_an_hour_whatever_the_numbers() {
        for (int i = 0; i < 20; i++)
            assertTrue(limits.admit("+9990000010" + i, false, "10.0.0.1", settings, NOW));

        assertFalse(limits.admit("+99900000200", false, "10.0.0.1", settings, NOW));
        assertTrue(limits.admit("+99900000200", false, "10.0.0.2", settings, NOW));
    }

    @Test
    void the_addresses_of_one_ipv6_64_share_one_allowance() {
        for (int i = 0; i < 20; i++)
            assertTrue(limits.admit("+9990000010" + i, false, "2001:db8:0:1::" + (i + 1), settings, NOW));

        for (String same : List.of("2001:DB8:0:1:ffff:ffff:ffff:ffff", "[2001:db8:0:1::1]", "2001:db8:0:1::1%eth0"))
            assertFalse(limits.admit("+99900000200", false, same, settings, NOW), same);

        assertTrue(limits.admit("+99900000200", false, "2001:db8:0:2::1", settings, NOW));
    }

    @Test
    void an_ipv4_mapped_address_is_the_ipv4_client_it_maps() {
        for (int i = 0; i < 20; i++)
            assertTrue(limits.admit("+9990000010" + i, false, "10.0.0.1", settings, NOW));

        for (String same : List.of("::ffff:10.0.0.1", "::ffff:a00:1", "0:0:0:0:0:ffff:a00:1"))
            assertFalse(limits.admit("+99900000200", false, same, settings, NOW), same);

        assertTrue(limits.admit("+99900000200", false, "::ffff:10.0.0.2", settings, NOW));
    }

    @Test
    void a_text_that_is_no_address_is_counted_as_it_stands() {
        for (String text : List.of("", "unknown", "proxy.example", "a:b", "1:2:3:4:5:6:7:8:9"))
            assertTrue(limits.admit("+99900000001", false, text, settings, NOW), text);

        assertEquals(15, store.lifespans.size());
    }

    @Test
    void the_realm_sends_five_hundred_codes_an_hour_whatever_the_numbers_and_addresses() {
        for (int i = 0; i < 500; i++)
            assertTrue(limits.admit("+999" + (10_000_000 + i), false, "10.0." + (i / 200) + "." + (i % 200), settings, NOW));

        assertFalse(limits.admit("+99920000000", false, "192.0.2.1", settings, NOW));
    }

    @Test
    void a_burst_to_one_number_is_sent_no_more_codes_than_its_limit() throws Exception {
        assertEquals(5, admittedOf(64, i -> limits.admit("+99900000001", false, "10.0.0." + i, settings, NOW)));
    }

    @Test
    void a_burst_from_one_address_is_sent_no_more_codes_than_its_limit() throws Exception {
        assertEquals(20, admittedOf(64, i -> limits.admit("+999" + (10_000_000 + i), false, "10.0.0.1", settings, NOW)));
    }

    @Test
    void a_burst_over_the_realm_is_sent_no_more_codes_than_its_limit() throws Exception {
        Settings ten = Settings.read(Map.of("realmSends", "10")::get, false);

        assertEquals(10, admittedOf(64, i -> limits.admit("+999" + (10_000_000 + i), false, "10.0.0." + i, ten, NOW)));
    }

    /** How many of so many sends, released together over a slow store, are admitted. */
    private int admittedOf(int sends, IntPredicate send) throws Exception {
        store.delayMillis = 1;
        CountDownLatch together = new CountDownLatch(1);
        List<Future<Boolean>> verdicts = new ArrayList<>();
        int admitted = 0;

        try (ExecutorService threads = Executors.newFixedThreadPool(sends)) {
            for (int i = 0; i < sends; i++) {
                int each = i;
                verdicts.add(threads.submit(() -> {
                    together.await();

                    return send.test(each);
                }));
            }

            together.countDown();
            for (Future<Boolean> verdict : verdicts)
                admitted += verdict.get() ? 1 : 0;
        }

        return admitted;
    }

    @Test
    void a_refused_send_moves_no_counter() {
        for (int i = 0; i < 5; i++)
            limits.admit("+99900000001", false, "10.0.0.1", settings, NOW);

        Set<String> before = Set.copyOf(store.lifespans.keySet());
        assertFalse(limits.admit("+99900000001", false, "10.0.0.1", settings, NOW));

        assertEquals(before, store.lifespans.keySet());
    }

    @Test
    void the_window_ends_on_the_hour_and_the_count_starts_again() {
        for (int i = 0; i < 5; i++)
            limits.admit("+99900000001", false, "10.0.0.1", settings, NOW.plus(Duration.ofMinutes(i * 10)));

        assertFalse(limits.admit("+99900000001", false, "10.0.0.1", settings, NOW.plus(Duration.ofMinutes(59))));
        assertTrue(limits.admit("+99900000001", false, "10.0.0.1", settings, NOW.plus(Duration.ofMinutes(60))));
    }

    @Test
    void every_slot_outlives_its_window_whenever_in_it_the_send_came() {
        limits.admit("+99900000001", false, "10.0.0.1", settings, NOW);
        limits.admit("+99900000001", false, "10.0.0.1", settings, NOW.plus(Duration.ofMinutes(45)));

        assertEquals(6, store.lifespans.size());
        assertTrue(
            store.lifespans.values().stream().allMatch(seconds -> seconds > Settings.WINDOW.toSeconds()),
            store.lifespans.toString());
    }

    @Test
    void no_key_of_the_store_holds_the_number_or_the_address() {
        limits.admit("+99900000001", false, "10.0.0.1", settings, NOW);
        limits.lockCreation("+99900000001");

        assertEquals(4, store.lifespans.size());
        assertTrue(
            store.lifespans.keySet().stream().noneMatch(k -> k.contains("99900000001") || k.contains("10.0.0.1")));
    }

    @Test
    void a_code_gives_up_its_attempts_once_each_and_then_none() {
        for (int i = 0; i < 5; i++)
            assertTrue(limits.takeAttempt("salt-one", 5, 300));

        assertFalse(limits.takeAttempt("salt-one", 5, 300));
        assertTrue(limits.takeAttempt("salt-two", 5, 300), "another code's attempts are its own");
    }

    @Test
    void a_browser_that_signed_in_before_has_an_allowance_strangers_cannot_spend() {
        for (int i = 0; i < 5; i++)
            assertTrue(limits.admit("+99900000001", false, "10.0.0." + i, settings, NOW));

        assertFalse(limits.admit("+99900000001", false, "10.0.0.9", settings, NOW));
        for (int i = 0; i < 5; i++)
            assertTrue(limits.admit("+99900000001", true, "10.0.1." + i, settings, NOW));

        assertFalse(limits.admit("+99900000001", true, "10.0.1.9", settings, NOW), "its own allowance ends too");
    }

    @Test
    void a_known_browser_is_still_counted_by_its_address() {
        for (int i = 0; i < 20; i++)
            assertTrue(limits.admit("+9990000010" + i, false, "10.0.0.1", settings, NOW));

        assertFalse(limits.admit("+99900000001", true, "10.0.0.1", settings, NOW));
    }

    @Test
    void a_number_is_typed_twenty_codes_a_day_whatever_the_codes_and_then_none() {
        for (int i = 0; i < 20; i++) {
            assertTrue(limits.attemptsLeft("+99900000001", false, settings, NOW));
            assertTrue(limits.takeNumberAttempt("+99900000001", false, settings, NOW.plusSeconds(i * 1800)));
        }

        Instant evening = NOW.plus(Duration.ofHours(15));
        assertFalse(limits.attemptsLeft("+99900000001", false, settings, evening));
        assertFalse(limits.takeNumberAttempt("+99900000001", false, settings, evening));
        assertTrue(limits.takeNumberAttempt("+99900000002", false, settings, evening), "another number's are its own");
        assertTrue(limits.takeNumberAttempt("+99900000001", true, settings, evening), "so are a known browser's");
        assertTrue(limits.takeNumberAttempt("+99900000001", false, settings, NOW.plus(Duration.ofHours(16))));
    }

    @Test
    void a_burst_of_codes_typed_for_one_number_is_compared_no_more_than_its_day_allows() throws Exception {
        assertEquals(20, admittedOf(64, i -> limits.takeNumberAttempt("+99900000001", false, settings, NOW)));
    }

    @Test
    void a_typed_codes_slot_outlives_its_day_and_does_not_name_the_number() {
        limits.takeNumberAttempt("+99900000001", false, settings, NOW);

        Map.Entry<String, Long> slot = store.lifespans.entrySet().iterator().next();
        assertTrue(slot.getValue() > Settings.ATTEMPT_WINDOW.toSeconds());
        assertFalse(slot.getKey().contains("99900000001"));
    }

    @Test
    void a_browsers_proof_holds_for_its_number_until_its_end_and_does_not_name_it() {
        String proof = limits.browserProof("+99900000001", NOW.plusSeconds(60));

        assertFalse(proof.contains("99900000001"));
        assertTrue(limits.isKnownBrowser(proof, "+99900000001", NOW));
        assertFalse(limits.isKnownBrowser(proof, "+99900000002", NOW));
        assertFalse(limits.isKnownBrowser(proof, "+99900000001", NOW.plusSeconds(60)));
    }

    @Test
    void a_proof_nobody_here_made_is_none() {
        String proof = limits.browserProof("+99900000001", NOW.plusSeconds(60));
        String mac = proof.substring(proof.indexOf('.'));
        String later = NOW.plusSeconds(6000).getEpochSecond() + mac;
        Limits other = new Limits(store, new SecretKeySpec(new byte[32], "HmacSHA256"), "another-realm");

        assertFalse(limits.isKnownBrowser(null, "+99900000001", NOW));
        for (String forged : List.of("", ".", mac, "99999999999999999999" + mac, "abc" + mac, later, proof + "0"))
            assertFalse(limits.isKnownBrowser(forged, "+99900000001", NOW), forged);
        assertFalse(other.isKnownBrowser(proof, "+99900000001", NOW));
    }

    @Test
    void a_second_lock_on_one_number_is_refused_while_the_first_holds() {
        assertTrue(limits.lockCreation("+99900000001"));
        assertFalse(limits.lockCreation("+99900000001"));
        assertTrue(limits.lockCreation("+99900000002"));
    }
}

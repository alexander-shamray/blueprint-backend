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
            assertTrue(limits.admit("+99900000001", "10.0.0." + i, settings, NOW.plusSeconds(i)));

        assertFalse(limits.admit("+99900000001", "10.0.0.9", settings, NOW.plusSeconds(10)));
    }

    @Test
    void an_address_asks_for_twenty_codes_an_hour_whatever_the_numbers() {
        for (int i = 0; i < 20; i++)
            assertTrue(limits.admit("+9990000010" + i, "10.0.0.1", settings, NOW));

        assertFalse(limits.admit("+99900000200", "10.0.0.1", settings, NOW));
        assertTrue(limits.admit("+99900000200", "10.0.0.2", settings, NOW));
    }

    @Test
    void the_addresses_of_one_ipv6_64_share_one_allowance() {
        for (int i = 0; i < 20; i++)
            assertTrue(limits.admit("+9990000010" + i, "2001:db8:0:1::" + (i + 1), settings, NOW));

        for (String same : List.of("2001:DB8:0:1:ffff:ffff:ffff:ffff", "[2001:db8:0:1::1]", "2001:db8:0:1::1%eth0"))
            assertFalse(limits.admit("+99900000200", same, settings, NOW), same);

        assertTrue(limits.admit("+99900000200", "2001:db8:0:2::1", settings, NOW));
    }

    @Test
    void an_ipv4_mapped_address_is_the_ipv4_client_it_maps() {
        for (int i = 0; i < 20; i++)
            assertTrue(limits.admit("+9990000010" + i, "10.0.0.1", settings, NOW));

        for (String same : List.of("::ffff:10.0.0.1", "::ffff:a00:1", "0:0:0:0:0:ffff:a00:1"))
            assertFalse(limits.admit("+99900000200", same, settings, NOW), same);

        assertTrue(limits.admit("+99900000200", "::ffff:10.0.0.2", settings, NOW));
    }

    @Test
    void a_text_that_is_no_address_is_counted_as_it_stands() {
        for (String text : List.of("", "unknown", "proxy.example", "a:b", "1:2:3:4:5:6:7:8:9"))
            assertTrue(limits.admit("+99900000001", text, settings, NOW), text);

        assertEquals(15, store.lifespans.size());
    }

    @Test
    void the_realm_sends_five_hundred_codes_an_hour_whatever_the_numbers_and_addresses() {
        for (int i = 0; i < 500; i++)
            assertTrue(limits.admit("+999" + (10_000_000 + i), "10.0." + (i / 200) + "." + (i % 200), settings, NOW));

        assertFalse(limits.admit("+99920000000", "192.0.2.1", settings, NOW));
    }

    @Test
    void a_burst_to_one_number_is_sent_no_more_codes_than_its_limit() throws Exception {
        assertEquals(5, admittedOf(64, i -> limits.admit("+99900000001", "10.0.0." + i, settings, NOW)));
    }

    @Test
    void a_burst_from_one_address_is_sent_no_more_codes_than_its_limit() throws Exception {
        assertEquals(20, admittedOf(64, i -> limits.admit("+999" + (10_000_000 + i), "10.0.0.1", settings, NOW)));
    }

    @Test
    void a_burst_over_the_realm_is_sent_no_more_codes_than_its_limit() throws Exception {
        Settings ten = Settings.read(Map.of("realmSends", "10")::get, false);

        assertEquals(10, admittedOf(64, i -> limits.admit("+999" + (10_000_000 + i), "10.0.0." + i, ten, NOW)));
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
            limits.admit("+99900000001", "10.0.0.1", settings, NOW);

        Set<String> before = Set.copyOf(store.lifespans.keySet());
        assertFalse(limits.admit("+99900000001", "10.0.0.1", settings, NOW));

        assertEquals(before, store.lifespans.keySet());
    }

    @Test
    void the_window_ends_on_the_hour_and_the_count_starts_again() {
        for (int i = 0; i < 5; i++)
            limits.admit("+99900000001", "10.0.0.1", settings, NOW.plus(Duration.ofMinutes(i * 10)));

        assertFalse(limits.admit("+99900000001", "10.0.0.1", settings, NOW.plus(Duration.ofMinutes(59))));
        assertTrue(limits.admit("+99900000001", "10.0.0.1", settings, NOW.plus(Duration.ofMinutes(60))));
    }

    @Test
    void every_slot_outlives_its_window_whenever_in_it_the_send_came() {
        limits.admit("+99900000001", "10.0.0.1", settings, NOW);
        limits.admit("+99900000001", "10.0.0.1", settings, NOW.plus(Duration.ofMinutes(45)));

        assertEquals(6, store.lifespans.size());
        assertTrue(
            store.lifespans.values().stream().allMatch(seconds -> seconds > Settings.WINDOW.toSeconds()),
            store.lifespans.toString());
    }

    @Test
    void no_key_of_the_store_holds_the_number_or_the_address() {
        limits.admit("+99900000001", "10.0.0.1", settings, NOW);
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
    void a_second_lock_on_one_number_is_refused_while_the_first_holds() {
        assertTrue(limits.lockCreation("+99900000001"));
        assertFalse(limits.lockCreation("+99900000001"));
        assertTrue(limits.lockCreation("+99900000002"));
    }
}

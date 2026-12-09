package blueprint.phonesignin;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.time.Duration;
import java.time.Instant;
import java.util.HashMap;
import java.util.Map;
import javax.crypto.spec.SecretKeySpec;
import org.junit.jupiter.api.Test;

class LimitsTest {

    private static final Instant NOW = Instant.parse("2026-12-10T08:00:00Z");

    /** Keycloak's store as a map; lifespans are recorded, and expiry is the window's own end. */
    private static final class MapStore implements Limits.Store {
        final Map<String, Map<String, String>> entries = new HashMap<>();
        final Map<String, Long> lifespans = new HashMap<>();

        @Override
        public Map<String, String> get(String key) {
            return entries.get(key);
        }

        @Override
        public void put(String key, long lifespanSeconds, Map<String, String> notes) {
            entries.put(key, notes);
            lifespans.put(key, lifespanSeconds);
        }

        @Override
        public boolean putIfAbsent(String key, long lifespanSeconds) {
            return entries.putIfAbsent(key, Map.of()) == null;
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
    void the_realm_sends_five_hundred_codes_an_hour_whatever_the_numbers_and_addresses() {
        for (int i = 0; i < 500; i++)
            assertTrue(limits.admit("+999" + (10_000_000 + i), "10.0." + (i / 200) + "." + (i % 200), settings, NOW));

        assertFalse(limits.admit("+99920000000", "192.0.2.1", settings, NOW));
    }

    @Test
    void a_refused_send_moves_no_counter() {
        for (int i = 0; i < 5; i++)
            limits.admit("+99900000001", "10.0.0.1", settings, NOW);

        Map<String, Map<String, String>> before = new HashMap<>(store.entries);
        assertFalse(limits.admit("+99900000001", "10.0.0.1", settings, NOW));

        assertEquals(before, store.entries);
    }

    @Test
    void the_window_ends_an_hour_after_its_first_send_and_the_count_starts_again() {
        for (int i = 0; i < 5; i++)
            limits.admit("+99900000001", "10.0.0.1", settings, NOW.plus(Duration.ofMinutes(i * 10)));

        assertFalse(limits.admit("+99900000001", "10.0.0.1", settings, NOW.plus(Duration.ofMinutes(59))));
        assertTrue(limits.admit("+99900000001", "10.0.0.1", settings, NOW.plus(Duration.ofMinutes(60))));
    }

    @Test
    void each_counter_expires_with_its_window_and_not_an_hour_after_its_last_send() {
        limits.admit("+99900000001", "10.0.0.1", settings, NOW);
        limits.admit("+99900000001", "10.0.0.1", settings, NOW.plus(Duration.ofMinutes(45)));

        assertTrue(store.lifespans.values().stream().allMatch(seconds -> seconds == 15 * 60L), store.lifespans.toString());
    }

    @Test
    void no_key_of_the_store_holds_the_number_or_the_address() {
        limits.admit("+99900000001", "10.0.0.1", settings, NOW);
        limits.lockCreation("+99900000001");

        assertEquals(4, store.entries.size());
        assertTrue(store.entries.keySet().stream().noneMatch(k -> k.contains("99900000001") || k.contains("10.0.0.1")));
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

package blueprint.phonesignin;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.net.URI;
import java.time.Duration;
import java.util.HashMap;
import java.util.Map;
import java.util.Set;
import org.junit.jupiter.api.Test;

class SettingsTest {

    private static Settings read(Map<String, String> options, boolean devMode) {
        return Settings.read(options::get, devMode);
    }

    @Test
    void with_neither_option_the_provider_is_not_named_and_the_figures_are_the_defaults() {
        Settings settings = read(Map.of(), false);

        assertFalse(settings.enabled());
        assertEquals(Set.of(), settings.countryCodes());
        assertEquals(6, settings.codeLength());
        assertEquals(Duration.ofMinutes(5), settings.codeLifespan());
        assertEquals(5, settings.codeAttempts());
        assertEquals(Duration.ofSeconds(60), settings.resendInterval());
        assertEquals(5, settings.numberSends());
        assertEquals(20, settings.addressSends());
        assertEquals(500, settings.realmSends());
        assertEquals(20, settings.numberAttempts());
        assertEquals(Duration.ofDays(90), settings.proofLifespan());
    }

    @Test
    void an_address_without_a_key_is_refused_at_startup() {
        IllegalStateException refused = assertThrows(
            IllegalStateException.class,
            () -> read(Map.of("smsBaseUrl", "https://sms.example/"), false));

        assertTrue(refused.getMessage().contains("sms-api-key"));
    }

    @Test
    void a_key_without_an_address_is_refused_at_startup() {
        assertThrows(IllegalStateException.class, () -> read(Map.of("smsApiKey", "k"), false));
    }

    @Test
    void plain_http_is_refused_outside_start_dev() {
        Map<String, String> options = Map.of("smsBaseUrl", "http://sms-simulator/", "smsApiKey", "k");

        IllegalStateException refused = assertThrows(IllegalStateException.class, () -> read(options, false));
        assertTrue(refused.getMessage().contains("start-dev"));
    }

    @Test
    void plain_http_is_accepted_under_start_dev() {
        Settings settings = read(Map.of("smsBaseUrl", "http://sms-simulator", "smsApiKey", "k"), true);

        assertTrue(settings.enabled());
        assertEquals(URI.create("http://sms-simulator/"), settings.smsBaseUrl());
    }

    @Test
    void https_is_accepted_in_any_mode() {
        assertTrue(read(Map.of("smsBaseUrl", "https://sms.example/", "smsApiKey", "k"), false).enabled());
    }

    @Test
    void an_address_of_another_scheme_is_refused() {
        assertThrows(
            IllegalStateException.class,
            () -> read(Map.of("smsBaseUrl", "ftp://sms.example/", "smsApiKey", "k"), true));
    }

    @Test
    void an_address_naming_no_host_is_refused_at_startup() {
        for (String address : new String[] {"https:///sms", "https:sms.example", "https://sms_provider/"}) {
            IllegalStateException refused = assertThrows(
                IllegalStateException.class,
                () -> read(Map.of("smsBaseUrl", address, "smsApiKey", "k"), false),
                address);
            assertTrue(refused.getMessage().contains("names no host"), refused.getMessage());
        }
    }

    @Test
    void calling_codes_are_read_with_or_without_their_plus_sign() {
        assertEquals(Set.of("7", "999"), read(Map.of("countryCodes", " +7, 999 "), false).countryCodes());
    }

    @Test
    void a_calling_code_that_is_not_one_is_refused() {
        assertThrows(IllegalStateException.class, () -> read(Map.of("countryCodes", "7,abc"), false));
        assertThrows(IllegalStateException.class, () -> read(Map.of("countryCodes", "0"), false));
        assertThrows(IllegalStateException.class, () -> read(Map.of("countryCodes", "1234"), false));
    }

    @Test
    void the_proof_lifespan_is_read_in_days() {
        assertEquals(Duration.ofDays(30), read(Map.of("proofLifespan", "30"), false).proofLifespan());
    }

    @Test
    void a_figure_is_read_and_one_that_is_not_a_positive_whole_number_is_refused_naming_its_option() {
        Map<String, String> options = new HashMap<>();
        options.put("numberSends", "3");
        assertEquals(3, read(options, false).numberSends());

        options.put("realmSends", "0");
        IllegalStateException refused = assertThrows(IllegalStateException.class, () -> read(options, false));
        assertTrue(refused.getMessage().contains("realm-sends"), refused.getMessage());
    }
}

package blueprint.phonesignin;

import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.time.Instant;
import org.junit.jupiter.api.Test;

class FailedResendTest {

    private static final String NUMBER = "+77011234567";
    private static final Instant NOW = Instant.ofEpochSecond(1_000_000);

    @Test
    void a_failed_resend_of_the_held_number_keeps_a_code_inside_its_lifespan() {
        assertTrue(PhoneSignInAuthenticator.holdsLiveCode(NUMBER, "hash", "1000001", NUMBER, NOW));
    }

    @Test
    void a_code_at_or_past_its_expiry_is_not_kept() {
        assertFalse(PhoneSignInAuthenticator.holdsLiveCode(NUMBER, "hash", "1000000", NUMBER, NOW));
        assertFalse(PhoneSignInAuthenticator.holdsLiveCode(NUMBER, "hash", "999999", NUMBER, NOW));
    }

    @Test
    void a_voided_code_is_not_kept() {
        assertFalse(PhoneSignInAuthenticator.holdsLiveCode(NUMBER, null, null, NUMBER, NOW));
    }

    @Test
    void a_failed_send_to_another_number_or_with_none_held_is_not_a_resend() {
        assertFalse(PhoneSignInAuthenticator.holdsLiveCode("+77019999999", "hash", "1000001", NUMBER, NOW));
        assertFalse(PhoneSignInAuthenticator.holdsLiveCode(null, null, null, NUMBER, NOW));
    }
}

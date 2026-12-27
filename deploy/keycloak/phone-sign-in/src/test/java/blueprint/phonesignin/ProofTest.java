package blueprint.phonesignin;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.time.Duration;
import java.time.Instant;
import org.junit.jupiter.api.Test;

class ProofTest {

    private static final Instant NOW = Instant.ofEpochSecond(1_000_000_000);
    private static final Duration LIFESPAN = Duration.ofDays(90);
    private static final Long LONG_AGO = 0L;

    @Test
    void a_proof_holds_until_its_date_and_not_at_it() {
        assertTrue(PhoneSignInAuthenticator.proofHolds("1000000001", LONG_AGO, LIFESPAN, NOW));
        assertFalse(PhoneSignInAuthenticator.proofHolds("1000000000", LONG_AGO, LIFESPAN, NOW));
        assertFalse(PhoneSignInAuthenticator.proofHolds("999999999", LONG_AGO, LIFESPAN, NOW));
    }

    @Test
    void an_account_with_no_date_is_dated_from_when_it_was_made() {
        long edge = NOW.minus(LIFESPAN).toEpochMilli();

        assertTrue(PhoneSignInAuthenticator.proofHolds(null, edge + 1, LIFESPAN, NOW));
        assertFalse(PhoneSignInAuthenticator.proofHolds(null, edge, LIFESPAN, NOW));
        assertFalse(PhoneSignInAuthenticator.proofHolds(null, null, LIFESPAN, NOW));
    }

    @Test
    void a_date_that_is_no_number_has_lapsed_however_new_the_account() {
        assertFalse(PhoneSignInAuthenticator.proofHolds("", NOW.toEpochMilli(), LIFESPAN, NOW));
        assertFalse(PhoneSignInAuthenticator.proofHolds("soon", NOW.toEpochMilli(), LIFESPAN, NOW));
    }

    @Test
    void the_date_written_is_the_proof_s_time_and_the_lifespan() {
        String until = PhoneSignInAuthenticator.lapsesAt(NOW, LIFESPAN);

        assertEquals(Long.toString(1_000_000_000L + 90 * 86_400), until);
        assertTrue(PhoneSignInAuthenticator.proofHolds(until, LONG_AGO, LIFESPAN, NOW));
    }
}

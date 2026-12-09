package blueprint.phonesignin;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.Optional;
import java.util.Set;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;
import org.junit.jupiter.api.Test;

class PhoneNumbersTest {

    @Test
    void spaces_dashes_and_parentheses_are_removed_before_the_pattern_is_asked() {
        assertEquals(Optional.of("+77011234567"), PhoneNumbers.normalise(" +7 (701) 123-45-67 "));
    }

    @ParameterizedTest
    @ValueSource(strings = {"", "77011234567", "+07011234567", "+7701", "+7701123456789012", "+7 701 abc", "++77011234567"})
    void a_number_the_user_profile_would_refuse_is_refused_here(String typed) {
        assertEquals(Optional.empty(), PhoneNumbers.normalise(typed));
    }

    @Test
    void no_number_is_no_number() {
        assertEquals(Optional.empty(), PhoneNumbers.normalise(null));
    }

    @Test
    void a_number_is_in_a_country_when_it_starts_with_one_of_the_calling_codes() {
        assertTrue(PhoneNumbers.inCountries("+77011234567", Set.of("7", "999")));
        assertTrue(PhoneNumbers.inCountries("+99900000001", Set.of("7", "999")));
        assertFalse(PhoneNumbers.inCountries("+447700900123", Set.of("7", "999")));
    }

    @Test
    void no_calling_codes_accept_no_number() {
        assertFalse(PhoneNumbers.inCountries("+77011234567", Set.of()));
    }
}

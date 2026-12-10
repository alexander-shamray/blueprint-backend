package blueprint.phonesignin;

import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;

class SecondFactorTest {

    @ParameterizedTest
    @ValueSource(strings = {"password", "password-history"})
    void a_password_and_the_passwords_a_history_policy_keeps_are_no_second_factor(String type) {
        assertFalse(PhoneSignInAuthenticator.isSecondFactor(type));
    }

    @ParameterizedTest
    @ValueSource(strings = {"otp", "webauthn", "webauthn-passwordless", "recovery-authn-codes"})
    void any_other_credential_is_a_second_factor(String type) {
        assertTrue(PhoneSignInAuthenticator.isSecondFactor(type));
    }
}

package blueprint.phonesignin;

import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.Set;
import org.junit.jupiter.api.Test;

class RoleHolderTest {

    private static final Set<String> DEFAULTS = Set.of("default-roles", "offline_access", "view-profile");

    @Test
    void an_account_with_no_role_or_only_the_ones_every_account_is_given_holds_none_beyond() {
        assertFalse(PhoneSignInAuthenticator.holdsRoleBeyond(Set.of(), DEFAULTS));
        assertFalse(PhoneSignInAuthenticator.holdsRoleBeyond(Set.of("offline_access"), DEFAULTS));
        assertFalse(PhoneSignInAuthenticator.holdsRoleBeyond(DEFAULTS, DEFAULTS));
    }

    @Test
    void one_role_more_is_a_role_the_shop_gave() {
        assertTrue(PhoneSignInAuthenticator.holdsRoleBeyond(Set.of("default-roles", "orders-manage"), DEFAULTS));
    }
}

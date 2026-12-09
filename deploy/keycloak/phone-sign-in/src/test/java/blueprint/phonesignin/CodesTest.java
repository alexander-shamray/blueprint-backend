package blueprint.phonesignin;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.HashSet;
import java.util.Set;
import org.junit.jupiter.api.Test;

class CodesTest {

    @Test
    void a_code_is_the_configured_number_of_decimal_digits() {
        for (int length : new int[] {4, 6, 8}) {
            String code = Codes.draw(length);
            assertEquals(length, code.length());
            assertTrue(code.chars().allMatch(Character::isDigit), code);
        }
    }

    @Test
    void codes_are_drawn_rather_than_repeated() {
        Set<String> drawn = new HashSet<>();
        for (int i = 0; i < 200; i++)
            drawn.add(Codes.draw(6));

        assertTrue(drawn.size() > 190, "200 draws of six digits gave " + drawn.size() + " distinct codes");
    }

    @Test
    void the_code_matches_its_hash_and_no_other_code_does() {
        String salt = Codes.salt();
        String hash = Codes.hash("123456", salt);

        assertTrue(Codes.matches("123456", salt, hash));
        assertTrue(Codes.matches(" 123456 ", salt, hash), "a pasted code keeps its spaces");
        assertFalse(Codes.matches("123457", salt, hash));
        assertFalse(Codes.matches("", salt, hash));
        assertFalse(Codes.matches(null, salt, hash));
    }

    @Test
    void the_hash_is_not_the_code_and_differs_by_salt() {
        String first = Codes.hash("123456", Codes.salt());
        String second = Codes.hash("123456", Codes.salt());

        assertFalse(first.contains("123456"));
        assertNotEquals(first, second);
    }

    @Test
    void a_hash_under_another_salt_does_not_match() {
        String hash = Codes.hash("123456", Codes.salt());

        assertFalse(Codes.matches("123456", Codes.salt(), hash));
    }
}

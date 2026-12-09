package blueprint.phonesignin;

import java.util.Optional;
import java.util.Set;
import java.util.regex.Pattern;

/** What the number page accepts: E.164 with its plus sign, the user profile's pattern for phoneNumber (ADR-270). */
final class PhoneNumbers {
    private static final Pattern E164 = Pattern.compile("^\\+[1-9][0-9]{6,14}$");
    private static final Pattern SEPARATORS = Pattern.compile("[\\s\\-()]");

    private PhoneNumbers() {
    }

    /** The number with spaces, dashes and parentheses removed, or empty where the rest is not E.164. */
    static Optional<String> normalise(String typed) {
        if (typed == null)
            return Optional.empty();

        String number = SEPARATORS.matcher(typed).replaceAll("");

        return E164.matcher(number).matches() ? Optional.of(number) : Optional.empty();
    }

    /** Whether the number starts with one of the calling codes, each given without its plus sign. */
    static boolean inCountries(String number, Set<String> callingCodes) {
        return callingCodes.stream().anyMatch(code -> number.startsWith("+" + code));
    }
}

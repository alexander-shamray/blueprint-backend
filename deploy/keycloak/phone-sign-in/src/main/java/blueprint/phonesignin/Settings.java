package blueprint.phonesignin;

import java.net.URI;
import java.time.Duration;
import java.util.Arrays;
import java.util.LinkedHashSet;
import java.util.Set;
import java.util.function.Function;
import java.util.regex.Pattern;

/**
 * The authenticator's provider options (ADR-303), read once at startup. A half-named provider, or a plain HTTP
 * address outside start-dev, is refused here, so it is found when Keycloak starts rather than at a first code.
 */
record Settings(
    URI smsBaseUrl,
    String smsApiKey,
    Set<String> countryCodes,
    int codeLength,
    Duration codeLifespan,
    int codeAttempts,
    Duration resendInterval,
    int numberSends,
    int addressSends,
    int realmSends,
    int numberAttempts,
    Duration smsTimeout,
    Duration proofLifespan) {

    /** The window every send limit counts over. */
    static final Duration WINDOW = Duration.ofHours(1);

    /** The window a number's typed codes are counted over (ADR-421). */
    static final Duration ATTEMPT_WINDOW = Duration.ofDays(1);

    private static final Pattern CALLING_CODE = Pattern.compile("^[1-9][0-9]{0,2}$");

    /** Whether a provider is named; with none, the authenticator always reports itself attempted. */
    boolean enabled() {
        return smsBaseUrl != null;
    }

    /**
     * The options as Keycloak hands them over, each looked up by its camel-case name.
     *
     * @param option   the option's value, or null where it is not set
     * @param devMode  whether Keycloak runs under start-dev, the one mode a plain HTTP address is accepted in
     */
    static Settings read(Function<String, String> option, boolean devMode) {
        String base = blankAsNull(option.apply("smsBaseUrl"));
        String key = blankAsNull(option.apply("smsApiKey"));

        if ((base == null) != (key == null))
            throw new IllegalStateException(
                "phone-sign-in names its SMS provider by both sms-base-url and sms-api-key, or by neither.");

        URI url = base == null ? null : address(base, devMode);

        return new Settings(
            url,
            key,
            callingCodes(option.apply("countryCodes")),
            positive(option, "codeLength", 6),
            Duration.ofSeconds(positive(option, "codeLifespan", 300)),
            positive(option, "codeAttempts", 5),
            Duration.ofSeconds(positive(option, "resendInterval", 60)),
            positive(option, "numberSends", 5),
            positive(option, "addressSends", 20),
            positive(option, "realmSends", 500),
            positive(option, "numberAttempts", 20),
            Duration.ofSeconds(positive(option, "smsTimeout", 5)),
            Duration.ofDays(positive(option, "proofLifespan", 90)));
    }

    private static URI address(String base, boolean devMode) {
        URI url;
        try {
            url = URI.create(base.endsWith("/") ? base : base + "/");
        } catch (IllegalArgumentException e) {
            throw new IllegalStateException("phone-sign-in's sms-base-url is not an address.", e);
        }

        // java.net.URI reads a host it cannot parse as none, and the send would fail at the first code asked for.
        String scheme = url.getScheme();
        if (("https".equalsIgnoreCase(scheme) || "http".equalsIgnoreCase(scheme)) && url.getHost() == null)
            throw new IllegalStateException("phone-sign-in's sms-base-url names no host.");

        if ("https".equalsIgnoreCase(scheme))
            return url;

        if ("http".equalsIgnoreCase(scheme)) {
            if (devMode)
                return url;

            throw new IllegalStateException(
                "phone-sign-in's sms-base-url is plain HTTP, which only start-dev accepts: the key would cross in clear.");
        }

        throw new IllegalStateException("phone-sign-in's sms-base-url is neither an http nor an https address.");
    }

    private static Set<String> callingCodes(String value) {
        Set<String> codes = new LinkedHashSet<>();
        if (value == null)
            return Set.of();

        for (String code : Arrays.stream(value.split(",")).map(String::strip).filter(c -> !c.isEmpty()).toList()) {
            String bare = code.startsWith("+") ? code.substring(1) : code;
            if (!CALLING_CODE.matcher(bare).matches())
                throw new IllegalStateException("phone-sign-in's country-codes holds '" + code + "', no calling code.");

            codes.add(bare);
        }

        return Set.copyOf(codes);
    }

    private static int positive(Function<String, String> option, String name, int fallback) {
        String value = blankAsNull(option.apply(name));
        if (value == null)
            return fallback;

        try {
            int parsed = Integer.parseInt(value);
            if (parsed > 0)
                return parsed;
        } catch (NumberFormatException e) {
            // Refused below, naming the option.
        }

        throw new IllegalStateException("phone-sign-in's " + kebab(name) + " is '" + value + "', not a positive whole number.");
    }

    /** The option's name as Keycloak's command line spells it. */
    static String kebab(String name) {
        return name.replaceAll("([A-Z])", "-$1").toLowerCase(java.util.Locale.ROOT);
    }

    private static String blankAsNull(String value) {
        return value == null || value.isBlank() ? null : value.strip();
    }
}

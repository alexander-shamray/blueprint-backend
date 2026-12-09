package blueprint.phonesignin;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.Properties;
import java.util.ServiceLoader;
import org.junit.jupiter.api.Test;
import org.keycloak.authentication.AuthenticatorFactory;

/**
 * What the JAR must carry besides its classes, read from the classpath the build packs: a build that dropped its
 * resources once loaded no factory and failed only at Keycloak's first sign-in.
 */
class PackagingTest {

    private static final List<String> LANGUAGES = List.of("en", "kk", "ru");

    @Test
    void the_factory_is_registered_for_keycloak_to_find_under_its_id() {
        assertTrue(
            ServiceLoader.load(AuthenticatorFactory.class).stream()
                .anyMatch(factory -> factory.type() == PhoneSignInAuthenticatorFactory.class),
            "META-INF/services does not name the factory");
        assertEquals("phone-sign-in", new PhoneSignInAuthenticatorFactory().getId());
    }

    @Test
    void both_pages_are_packed() {
        for (String page : List.of("phone-sign-in-number.ftl", "phone-sign-in-code.ftl"))
            assertNotNull(getClass().getClassLoader().getResource("theme-resources/templates/" + page), page);
    }

    @Test
    void every_language_carries_every_key_the_english_bundle_does() throws IOException {
        Properties english = bundle("en");
        assertTrue(english.containsKey("phoneSignInSms"));

        for (String language : LANGUAGES)
            assertEquals(english.keySet(), bundle(language).keySet(), language);
    }

    private Properties bundle(String language) throws IOException {
        String name = "theme-resources/messages/messages_" + language + ".properties";
        try (InputStream stream = getClass().getClassLoader().getResourceAsStream(name)) {
            assertNotNull(stream, name);
            Properties properties = new Properties();
            properties.load(new InputStreamReader(stream, StandardCharsets.UTF_8));

            return properties;
        }
    }
}

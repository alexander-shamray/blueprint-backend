package blueprint.phonesignin;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.junit.jupiter.api.Test;

/**
 * The Keycloak this is compiled against is the Keycloak it is loaded into: an extension built against one and run
 * in another fails only at its first sign-in (ADR-302).
 */
class PinTest {

    private static final Pattern POM = Pattern.compile("<keycloak\\.version>([^<]+)</keycloak\\.version>");
    private static final Pattern FROM = Pattern.compile("^FROM\\s+quay\\.io/keycloak/keycloak:(\\S+?)(?:-\\d+)?(?:\\s+AS\\s+\\S+)?\\s*$");

    @Test
    void the_provided_modules_are_the_version_of_the_image_the_jar_is_copied_into() throws IOException {
        Matcher pom = POM.matcher(Files.readString(Path.of("pom.xml")));
        assertTrue(pom.find(), "pom.xml names no keycloak.version");

        List<String> froms = Files.readAllLines(Path.of("Dockerfile")).stream()
            .filter(line -> line.startsWith("FROM "))
            .toList();
        Matcher image = FROM.matcher(froms.get(froms.size() - 1));
        assertTrue(image.matches(), "the Dockerfile's last stage does not start from Keycloak's image: " + froms);

        assertEquals(image.group(1), pom.group(1));
    }
}

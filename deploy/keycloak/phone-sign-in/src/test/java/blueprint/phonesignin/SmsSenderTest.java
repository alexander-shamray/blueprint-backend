package blueprint.phonesignin;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import com.sun.net.httpserver.HttpServer;
import java.io.IOException;
import java.net.InetSocketAddress;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.time.Instant;
import java.util.ArrayDeque;
import java.util.Deque;
import java.util.List;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;

/** Each answer of ADR-303's table against the JDK's own HTTP server, scripted one answer per request. */
class SmsSenderTest {

    /** A request as the provider saw it. */
    private record Seen(String method, String path, String authorization, String body) {
    }

    /** Drops the connection with no answer. */
    private static final int DROPPED = -1;

    /** Holds the request until the test has ended. */
    private static final int HELD = -2;

    /** An answer: a status, DROPPED or HELD. */
    private final Deque<Integer> answers = new ArrayDeque<>();
    private final CountDownLatch ended = new CountDownLatch(1);
    private final List<Seen> seen = new CopyOnWriteArrayList<>();
    private HttpServer server;
    private SmsSender sender;

    @BeforeEach
    void start() throws IOException {
        server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
        server.createContext("/", exchange -> {
            String body = new String(exchange.getRequestBody().readAllBytes(), StandardCharsets.UTF_8);
            seen.add(new Seen(
                exchange.getRequestMethod(),
                exchange.getRequestURI().getPath(),
                exchange.getRequestHeaders().getFirst("Authorization"),
                body));

            int status = answers.remove();
            if (status == HELD) {
                try {
                    ended.await(30, TimeUnit.SECONDS);
                } catch (InterruptedException e) {
                    Thread.currentThread().interrupt();
                }
                status = 202;
            }

            if (status != DROPPED)
                exchange.sendResponseHeaders(status, -1);
            exchange.close();
        });
        server.setExecutor(java.util.concurrent.Executors.newCachedThreadPool());
        server.start();

        // Long, as the image's build runs this beside every other image's, where a first call can take seconds.
        sender = sender(Duration.ofSeconds(30));
    }

    private SmsSender sender(Duration timeout) {
        return new SmsSender(
            URI.create("http://127.0.0.1:" + server.getAddress().getPort() + "/"),
            "local-dev-sms",
            timeout);
    }

    @AfterEach
    void stop() {
        ended.countDown();
        server.stop(0);
    }

    private SmsSender.Outcome send() {
        return sender.send("+99900000001", "123456 is your code", Instant.parse("2026-12-10T08:05:00Z"));
    }

    @Test
    void accepted_is_one_put_under_a_new_id_with_the_key_as_a_bearer_and_the_expiry() {
        answers.add(202);

        assertEquals(SmsSender.Outcome.ACCEPTED, send());

        assertEquals(1, seen.size());
        Seen request = seen.get(0);
        assertEquals("PUT", request.method());
        assertTrue(request.path().matches("^/v1/messages/[0-9a-f-]{36}$"), request.path());
        assertEquals("Bearer local-dev-sms", request.authorization());
        assertEquals(
            "{\"to\":\"+99900000001\",\"text\":\"123456 is your code\",\"expiresAt\":\"2026-12-10T08:05:00Z\"}",
            request.body());
    }

    @Test
    void refused_is_the_number_and_is_not_repeated() {
        answers.add(422);

        assertEquals(SmsSender.Outcome.REFUSED, send());
        assertEquals(1, seen.size());
    }

    @ParameterizedTest
    @ValueSource(ints = {401, 403})
    void a_refused_key_is_not_repeated(int status) {
        answers.add(status);

        assertEquals(SmsSender.Outcome.KEY_REFUSED, send());
        assertEquals(1, seen.size());
    }

    @ParameterizedTest
    @ValueSource(ints = {408, 429, 500, 502, 503})
    void a_passing_fault_is_repeated_once_under_the_same_id(int status) {
        answers.add(status);
        answers.add(202);

        assertEquals(SmsSender.Outcome.ACCEPTED, send());
        assertEquals(2, seen.size());
        assertEquals(seen.get(0).path(), seen.get(1).path());
    }

    @Test
    void a_passing_fault_twice_is_unavailable_and_no_third_put_is_sent() {
        answers.add(503);
        answers.add(503);
        answers.add(202);

        assertEquals(SmsSender.Outcome.UNAVAILABLE, send());
        assertEquals(2, seen.size());
    }

    @Test
    void no_answer_is_a_passing_fault() {
        answers.add(DROPPED);
        answers.add(202);

        assertEquals(SmsSender.Outcome.ACCEPTED, send());
        assertEquals(2, seen.size());
        assertEquals(seen.get(0).path(), seen.get(1).path());
    }

    /** Only the outcome: a slow machine may end either call before the server has seen it. */
    @Test
    void no_answer_within_the_timeout_is_no_answer() {
        answers.add(HELD);
        answers.add(HELD);
        sender = sender(Duration.ofMillis(200));

        assertEquals(SmsSender.Outcome.UNAVAILABLE, send());
    }

    @Test
    void another_answer_is_unavailable_and_not_repeated() {
        answers.add(400);

        assertEquals(SmsSender.Outcome.UNAVAILABLE, send());
        assertEquals(1, seen.size());
    }

    @Test
    void a_text_is_escaped_as_a_json_string() {
        assertEquals("\"a\\\"b\\\\c\\nd\\u0001\"", SmsSender.json("a\"b\\c\nd\u0001"));
    }
}

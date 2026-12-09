package blueprint.phonesignin;

import java.io.IOException;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.time.Duration;
import java.time.Instant;
import java.time.format.DateTimeFormatter;
import java.util.UUID;

/**
 * One text over sms-provider-v1 (ADR-270): a PUT under a new id, repeated once under the same id where the
 * protocol says the caller repeats, which the id makes safe. No status is read (ADR-301).
 */
final class SmsSender {

    /** What the provider's answer means for the page. */
    enum Outcome {
        /** 202: the code page. */
        ACCEPTED,
        /** 422: this number cannot receive a code. */
        REFUSED,
        /** 429, 408, any 5xx or no answer twice, or any other answer: try again later. */
        UNAVAILABLE,
        /** 401 or 403: try again later, and the operator is told the key was refused. */
        KEY_REFUSED
    }

    private final URI base;
    private final String key;
    private final Duration timeout;
    private final HttpClient http;

    SmsSender(URI base, String key, Duration timeout) {
        this.base = base;
        this.key = key;
        this.timeout = timeout;
        this.http = HttpClient.newBuilder().connectTimeout(timeout).build();
    }

    Outcome send(String to, String text, Instant expiresAt) {
        URI message = base.resolve("v1/messages/" + UUID.randomUUID());
        String body = "{\"to\":" + json(to) + ",\"text\":" + json(text) + ",\"expiresAt\":"
            + json(DateTimeFormatter.ISO_INSTANT.format(expiresAt)) + "}";

        int first = once(message, body);

        return outcomeOf(repeated(first) ? once(message, body) : first);
    }

    /** The answers the protocol has the caller repeat under the same id; -1 is no answer within the timeout. */
    static boolean repeated(int status) {
        return status == -1 || status == 408 || status == 429 || status >= 500;
    }

    private int once(URI message, String body) {
        HttpRequest request = HttpRequest.newBuilder(message)
            .timeout(timeout)
            .header("Authorization", "Bearer " + key)
            .header("Content-Type", "application/json")
            .PUT(HttpRequest.BodyPublishers.ofString(body))
            .build();

        try {
            return http.send(request, HttpResponse.BodyHandlers.discarding()).statusCode();
        } catch (IOException e) {
            return -1;
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
            return -1;
        }
    }

    static Outcome outcomeOf(int status) {
        return switch (status) {
            case 202 -> Outcome.ACCEPTED;
            case 422 -> Outcome.REFUSED;
            case 401, 403 -> Outcome.KEY_REFUSED;
            default -> Outcome.UNAVAILABLE;
        };
    }

    /** A JSON string literal; the number is E.164 and the text a bundle's, but neither is trusted to need none. */
    static String json(String value) {
        StringBuilder out = new StringBuilder(value.length() + 2).append('"');
        for (char c : value.toCharArray()) {
            switch (c) {
                case '"' -> out.append("\\\"");
                case '\\' -> out.append("\\\\");
                case '\n' -> out.append("\\n");
                case '\r' -> out.append("\\r");
                case '\t' -> out.append("\\t");
                default -> {
                    if (c < 0x20)
                        out.append(String.format("\\u%04x", (int) c));
                    else
                        out.append(c);
                }
            }
        }

        return out.append('"').toString();
    }
}

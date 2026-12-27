using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace PspSimulator;

/// <summary>Signs a notification as a channel would, from <c>docs/protocols/README.md</c>, not the adapter.</summary>
/// <remarks>ADR-249: the simulator's provider side and the tests sign with this one copy.</remarks>
public static class NotificationSigner
{
    public const string TimestampHeader = "X-Signature-Timestamp";
    public const string SignatureHeader = "X-Signature";

    /// <summary>The body of one neutral notification; <paramref name="extra"/> is appended as more members.</summary>
    public static string Body(
        string eventId,
        string reference,
        string kind,
        long amountMinor = 4210,
        string currency = "EUR",
        string? extra = null) =>
        $"{{\"eventId\":\"{eventId}\",\"reference\":\"{reference}\",\"kind\":\"{kind}\"," +
        $"\"amountMinor\":{amountMinor.ToString(CultureInfo.InvariantCulture)},\"currency\":\"{currency}\"," +
        $"\"occurredAt\":\"{DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)}\"" +
        $"{(extra is null ? "" : "," + extra)}}}";

    /// <summary>A request to <paramref name="channel"/>'s ingress, signed with <paramref name="secret"/>.</summary>
    public static HttpRequestMessage Request(string channel, string secret, string body, DateTimeOffset? at = null)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        string stamp = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        // Relative, so a base address that ends in a slash keeps its own path.
        HttpRequestMessage request = new(HttpMethod.Post, $"v1/payments/notifications/{channel}")
        {
            Content = new ByteArrayContent(bytes)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add(TimestampHeader, stamp);
        request.Headers.Add(SignatureHeader, Sign(secret, stamp, bytes));

        return request;
    }

    /// <summary>Lower-case hex HMAC-SHA256 over the timestamp, a full stop and the raw body.</summary>
    public static string Sign(string secret, string stamp, byte[] body)
    {
        byte[] signed = [.. Encoding.ASCII.GetBytes(stamp + "."), .. body];

        return Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed));
    }
}

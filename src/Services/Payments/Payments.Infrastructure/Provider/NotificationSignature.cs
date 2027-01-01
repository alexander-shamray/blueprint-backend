using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Payments.Application.Provider;

namespace Payments.Infrastructure.Provider;

/// <summary>The neutral protocol's signing rule, <c>docs/protocols/payment-provider.md</c>'s (ADR-234).</summary>
/// <remarks>ADR-234: HMAC-SHA256 over the timestamp, a full stop and the raw body, in lower-case hex.</remarks>
internal static class NotificationSignature
{
    public const string TimestampHeader = "X-Signature-Timestamp";
    public const string SignatureHeader = "X-Signature";

    private static readonly SearchValues<char> LowerHex = SearchValues.Create("0123456789abcdef");

    // Any key serves: what is computed under it is compared and thrown away.
    private const string Unkeyed = "";

    /// <summary>How far a timestamp may sit from now, either way, before a replay is assumed.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    /// <exception cref="NotificationRejectedException">It is signed with none of the secrets, or not now.</exception>
    public static void Verify(ProviderNotificationRequest request, IReadOnlyList<string> secrets, DateTimeOffset now)
    {
        string stamp = Single(request, TimestampHeader);
        string signature = Single(request, SignatureHeader);

        if (!long.TryParse(stamp, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
            throw new NotificationRejectedException(NotificationRejectedException.Malformed);

        // Lower case only, as the protocol's document says: one signature has one spelling.
        if (signature.Length != 64 || signature.AsSpan().ContainsAnyExcept(LowerHex))
            throw new NotificationRejectedException(NotificationRejectedException.Malformed);

        byte[] given = Convert.FromHexString(signature);

        // Every secret is tried, with no early exit: the time taken does not say which one matched (ADR-241).
        bool matched = false;
        foreach (string secret in secrets)
            matched |= CryptographicOperations.FixedTimeEquals(Compute(secret, stamp, request.Body.Span), given);

        // With no secret nothing is accepted, since an unsigned notification is anyone's; one signature is still
        // computed, so how soon it is refused does not say that the channel has no secret (ADR-245).
        if (secrets.Count == 0)
        {
            _ = CryptographicOperations.FixedTimeEquals(Compute(Unkeyed, stamp, request.Body.Span), given);
            throw new NotificationRejectedException(NotificationRejectedException.Signature);
        }

        // The signature before the clock, so an unsigned caller learns nothing about the window.
        if (!matched)
            throw new NotificationRejectedException(NotificationRejectedException.Signature);

        long age = now.ToUnixTimeSeconds() - seconds;
        if (Math.Abs(age) > (long)Window.TotalSeconds)
            throw new NotificationRejectedException(NotificationRejectedException.Timestamp);
    }

    public static byte[] Compute(string secret, string timestamp, ReadOnlySpan<byte> body)
    {
        byte[] prefix = Encoding.ASCII.GetBytes(timestamp + ".");
        byte[] signed = new byte[prefix.Length + body.Length];
        prefix.CopyTo(signed, 0);
        body.CopyTo(signed.AsSpan(prefix.Length));

        return HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed);
    }

    // Exactly one value under every spelling of the name: a repeated header is two claims, and choosing between
    // them is the sender's to do.
    private static string Single(ProviderNotificationRequest request, string header)
    {
        string? found = null;
        int count = 0;

        foreach ((string name, IReadOnlyList<string> values) in request.Headers)
        {
            if (!string.Equals(name, header, StringComparison.OrdinalIgnoreCase))
                continue;

            count += values.Count;
            found = values.Count > 0 ? values[0] : null;
        }

        return count == 1 && !string.IsNullOrWhiteSpace(found)
            ? found
            : throw new NotificationRejectedException(NotificationRejectedException.Malformed);
    }
}

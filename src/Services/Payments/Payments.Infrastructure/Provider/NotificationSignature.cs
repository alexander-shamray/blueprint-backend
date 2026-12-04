using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Payments.Application.Provider;

namespace Payments.Infrastructure.Provider;

/// <summary>The neutral protocol's signing rule, which <c>docs/protocols/README.md</c> owns (ADR-233).</summary>
/// <remarks>ADR-233: HMAC-SHA256 over the timestamp, a full stop and the raw body, in lower-case hex.</remarks>
internal static class NotificationSignature
{
    public const string TimestampHeader = "X-Signature-Timestamp";
    public const string SignatureHeader = "X-Signature";

    private static readonly SearchValues<char> LowerHex = SearchValues.Create("0123456789abcdef");

    /// <summary>How far a timestamp may sit from now, either way, before a replay is assumed.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    /// <exception cref="NotificationRejectedException">It is not signed with the secret, or not now.</exception>
    public static void Verify(ProviderNotificationRequest request, string? secret, DateTimeOffset now)
    {
        string stamp = Single(request, TimestampHeader);
        string signature = Single(request, SignatureHeader);

        if (!long.TryParse(stamp, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
            throw new NotificationRejectedException(NotificationRejectedException.Malformed);

        // A channel with no secret accepts nothing: an unsigned notification is anyone's.
        if (string.IsNullOrEmpty(secret))
            throw new NotificationRejectedException(NotificationRejectedException.Signature);

        // Lower case only, as the protocol's document says: one signature has one spelling.
        if (signature.Length != 64 || signature.AsSpan().ContainsAnyExcept(LowerHex))
            throw new NotificationRejectedException(NotificationRejectedException.Malformed);

        byte[] expected = Compute(secret, stamp, request.Body.Span);
        byte[] given = Convert.FromHexString(signature);

        // The signature before the clock, so an unsigned caller learns nothing about the window.
        if (!CryptographicOperations.FixedTimeEquals(expected, given))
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

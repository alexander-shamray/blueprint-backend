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

        byte[] expected = Compute(secret, stamp, request.Body.Span);
        byte[] given;
        try
        {
            given = Convert.FromHexString(signature);
        }
        catch (FormatException)
        {
            throw new NotificationRejectedException(NotificationRejectedException.Malformed);
        }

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

    // Exactly one value: a repeated header is two claims, and choosing between them is the sender's to do.
    private static string Single(ProviderNotificationRequest request, string header)
    {
        foreach ((string name, IReadOnlyList<string> values) in request.Headers)
        {
            if (string.Equals(name, header, StringComparison.OrdinalIgnoreCase))
            {
                return values.Count == 1 && !string.IsNullOrWhiteSpace(values[0])
                    ? values[0]
                    : throw new NotificationRejectedException(NotificationRejectedException.Malformed);
            }
        }

        throw new NotificationRejectedException(NotificationRejectedException.Malformed);
    }
}

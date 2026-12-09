namespace Notifications.Application.Sms;

/// <summary>The SMS provider in this service's words, and the one place an adapter goes (§3.1).</summary>
/// <remarks>
/// A fault throws <see cref="SmsUnavailableException"/> and is never a <see cref="SmsResult"/>, so a provider's
/// outage cannot reach a row as a refusal.
/// </remarks>
public interface ISmsChannel
{
    Task<SmsResult> SendAsync(OutboundSms message, CancellationToken ct);

    /// <summary>The status of the text sent under <paramref name="notificationId"/>, which a fault never is.</summary>
    Task<SmsStatus> ReadAsync(Guid notificationId, CancellationToken ct);
}

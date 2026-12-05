namespace Payments.Domain.Notifications;

/// <summary>The log of reported events, unique on the channel and the channel's own event id (ADR-236).</summary>
public interface IPaymentNotificationLog
{
    /// <summary>Whether this event was taken before; asked under the order's lock, or two deliveries pass.</summary>
    Task<bool> HoldsAsync(string channel, string eventId, CancellationToken ct);

    void Add(PaymentNotification notification);
}

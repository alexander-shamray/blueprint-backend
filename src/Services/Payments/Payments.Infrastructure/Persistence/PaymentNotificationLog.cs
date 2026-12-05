using Microsoft.EntityFrameworkCore;
using Payments.Domain.Notifications;

namespace Payments.Infrastructure.Persistence;

/// <summary>The log on the write-side context, so a row commits with the intent it moved (ADR-241).</summary>
internal sealed class PaymentNotificationLog(PaymentsDbContext db) : IPaymentNotificationLog
{
    public Task<bool> HoldsAsync(string channel, string eventId, CancellationToken ct) =>
        db.PaymentNotifications.AnyAsync(n => n.Channel == channel && n.EventId == eventId, ct);

    public void Add(PaymentNotification notification) => db.Add(notification);
}

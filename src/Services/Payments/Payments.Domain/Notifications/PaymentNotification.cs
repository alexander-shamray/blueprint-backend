using Payments.Domain.Orders;

namespace Payments.Domain.Notifications;

/// <summary>One event a channel reported, and what Payments did with it (ADR-241).</summary>
/// <remarks>
/// ADR-241: the row records that an event was taken, so its repeat changes nothing. It holds the neutral fields
/// and no payer, and is no aggregate: it is written beside the intent it moved, in that intent's unit of work.
/// </remarks>
public sealed class PaymentNotification
{
    public PaymentNotification(
        string channel,
        string eventId,
        OrderId orderId,
        string reference,
        string kind,
        decimal amount,
        string currency,
        DateTimeOffset occurredAt,
        DateTimeOffset receivedAt,
        string outcome)
    {
        Channel = channel;
        EventId = eventId;
        OrderId = orderId;
        Reference = reference;
        Kind = kind;
        Amount = amount;
        Currency = currency;
        OccurredAt = occurredAt;
        ReceivedAt = receivedAt;
        Outcome = outcome;
    }

    public string Channel { get; private set; }

    public string EventId { get; private set; }

    public OrderId OrderId { get; private set; }

    public string Reference { get; private set; }

    public string Kind { get; private set; }

    public decimal Amount { get; private set; }

    public string Currency { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }

    public string Outcome { get; private set; }
}

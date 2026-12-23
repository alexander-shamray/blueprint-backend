using Common.Domain;
using Payments.Domain.Orders;

namespace Payments.Domain.Refunds.Events;

/// <summary>Raised once when a <see cref="Refund"/> is refused for good, at once or later (ADR-258).</summary>
/// <param name="Sequence">Zero for the order's first payment (ADR-372).</param>
public sealed record PaymentRefundFailedDomainEvent(
    OrderId OrderId,
    RefundId RefundId,
    string Reason,
    DateTimeOffset OccurredAt,
    int Sequence = 0) : IDomainEvent;

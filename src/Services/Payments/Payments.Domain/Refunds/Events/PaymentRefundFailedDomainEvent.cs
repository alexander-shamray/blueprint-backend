using Common.Domain;
using Payments.Domain.Orders;

namespace Payments.Domain.Refunds.Events;

/// <summary>Raised once when a <see cref="Refund"/> is refused for good, at once or later (ADR-258).</summary>
/// <param name="Sequence">Zero for the order's first payment (ADR-372).</param>
/// <param name="EndedAttempt">The attempt its payment was, where that had ended for a new price (ADR-415).</param>
public sealed record PaymentRefundFailedDomainEvent(
    OrderId OrderId,
    RefundId RefundId,
    string Reason,
    DateTimeOffset OccurredAt,
    int Sequence = 0,
    int? EndedAttempt = null) : IDomainEvent;

using Common.Domain;
using Payments.Domain.Orders;

namespace Payments.Domain.Refunds.Events;

/// <summary>Raised once when a <see cref="Refund"/> records money back: a void, or a refund that succeeded.</summary>
/// <param name="Lines">What its sender said it is for; null where nothing was said (ADR-361).</param>
/// <param name="Sequence">Zero for the order's first payment (ADR-372).</param>
/// <param name="EndedAttempt">The attempt its payment was, where that had ended for a new price (ADR-416).</param>
public sealed record PaymentRefundedDomainEvent(
    OrderId OrderId,
    RefundId RefundId,
    string Channel,
    string Reference,
    decimal Amount,
    string Currency,
    DateTimeOffset OccurredAt,
    IReadOnlyList<RefundLine>? Lines = null,
    int Sequence = 0,
    int? EndedAttempt = null) : IDomainEvent;

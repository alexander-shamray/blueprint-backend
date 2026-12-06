using Common.Domain;
using Payments.Domain.Orders;

namespace Payments.Domain.Refunds.Events;

/// <summary>Raised once when a <see cref="Refund"/> records money back: a void, or a refund that succeeded.</summary>
public sealed record PaymentRefundedDomainEvent(
    OrderId OrderId,
    RefundId RefundId,
    string Reference,
    decimal Amount,
    string Currency,
    DateTimeOffset OccurredAt) : IDomainEvent;

using Common.Application;

namespace Payments.Application.Refunds.RefundPayment;

/// <summary>Returns money a captured payment took, in whole or in part, for the bus and an operator (ADR-258).</summary>
/// <remarks>
/// Not keyed by <c>IIdempotentCommand</c>: <see cref="RefundId"/> is the key, since the refund's own row is what
/// <see cref="RefundPaymentHandler"/> finds under the lock, and the provider is sent the same id.
/// </remarks>
/// <param name="Reason">An open code for a person, sent to the provider and kept with the refund.</param>
public sealed record RefundPaymentCommand(Guid OrderId, Guid RefundId, decimal Amount, string Currency, string Reason)
    : ICommand<Result>;

using Common.Application;

namespace Payments.Application.Intents.GetPaymentAction;

/// <summary>What the order's own customer has to do to pay for it, while that is still possible (ADR-235).</summary>
public sealed record GetPaymentActionQuery(Guid OrderId) : IQuery<PaymentActionView?>;

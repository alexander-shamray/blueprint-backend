using Common.Application;

namespace Payments.Application.Intents.GetPaymentAction;

/// <summary>What the order's own customer has to do to pay for it, while that is still possible (ADR-235).</summary>
/// <param name="Sequence">Zero for the live attempt at the first payment, else a supplement's (ADR-372).</param>
public sealed record GetPaymentActionQuery(Guid OrderId, int Sequence = 0) : IQuery<PaymentActionView?>;

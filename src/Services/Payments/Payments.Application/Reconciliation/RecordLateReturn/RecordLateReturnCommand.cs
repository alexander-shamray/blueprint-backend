using Common.Application;
using Payments.Application.Provider;

namespace Payments.Application.Reconciliation.RecordLateReturn;

/// <summary>Records what came of returning money a provider took or held after a cancellation (ADR-255).</summary>
/// <remarks>Answers one of <see cref="ReconciliationOutcomes"/>: returned, returning, unreturned, or stale.</remarks>
/// <param name="Reference">The payment the provider was asked to undo, which the intent must still hold.</param>
/// <param name="Refusal">Null once the money is back, else why not, in the provider's code or this service's.</param>
/// <param name="Refund">This service's refund of it as the provider holds it; null for a void (ADR-258).</param>
/// <param name="InFlight">A refund is still to settle, so the checks go on and nothing is concluded.</param>
public sealed record RecordLateReturnCommand(
    Guid OrderId,
    string Reference,
    string? Refusal,
    LateRefund? Refund = null,
    bool InFlight = false)
    : ICommand<Result<string>>;

/// <summary>The late return's own refund: its money, and one of <see cref="ProviderRefund"/>'s statuses.</summary>
public sealed record LateRefund(decimal Amount, string Currency, string Status);

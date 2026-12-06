using Common.Application;

namespace Payments.Application.Reconciliation.RecordLateReturn;

/// <summary>Records what came of returning money a provider took or held after a cancellation (ADR-255).</summary>
/// <remarks>Answers <c>Returned</c> or <c>Unreturned</c>, or <c>Stale</c> for an intent that owes no return.</remarks>
/// <param name="Reference">The payment the provider was asked to undo, which the intent must still hold.</param>
/// <param name="Refusal">Null once the money is back, else why the provider would not return it.</param>
public sealed record RecordLateReturnCommand(Guid OrderId, string Reference, string? Refusal)
    : ICommand<Result<string>>;

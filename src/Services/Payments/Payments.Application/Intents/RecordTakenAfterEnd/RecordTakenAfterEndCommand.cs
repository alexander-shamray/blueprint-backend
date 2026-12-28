using Common.Application;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.RecordTakenAfterEnd;

/// <summary>Records that a provider took a cancelled payment whose reference was never recorded.</summary>
/// <remarks>ADR-417: answers false for an intent that moved on since the provider was read.</remarks>
public sealed record RecordTakenAfterEndCommand(PaymentIntentId Payment, string Reference) : ICommand<Result<bool>>;

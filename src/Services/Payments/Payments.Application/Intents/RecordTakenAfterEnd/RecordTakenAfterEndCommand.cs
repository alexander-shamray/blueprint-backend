using Common.Application;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.RecordTakenAfterEnd;

/// <summary>Records that a provider took a cancelled payment whose reference was never recorded (ADR-417).</summary>
/// <remarks>Answers whether it was recorded: false for an intent that moved on since the provider was read.</remarks>
public sealed record RecordTakenAfterEndCommand(PaymentIntentId Payment, string Reference) : ICommand<Result<bool>>;

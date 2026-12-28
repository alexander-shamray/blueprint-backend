using Common.Application;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.EndAttempt;

/// <summary>One unit under the order's lock: ends the attempt, or says whom to ask about it first.</summary>
/// <param name="Asked">The provider was asked and its answer applied, so what still waits is unpaid.</param>
public sealed record SettleAttemptCommand(PaymentIntentId Payment, bool Asked) : ICommand<Result<AttemptStep>>;

/// <summary>What the unit left to do: ask <see cref="Channel"/> about <see cref="Reference"/>, or nothing, with
/// neither set.</summary>
public sealed record AttemptStep(string? Channel, string? Reference);

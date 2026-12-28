using Common.Application;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.EndAttempt;

/// <summary>One unit under the order's lock: ends the attempt, or says whom to ask about it first.</summary>
public sealed record SettleAttemptCommand(PaymentIntentId Payment, AttemptReading Reading)
    : ICommand<Result<AttemptStep>>;

/// <summary>What the provider said of the attempt before this unit opened.</summary>
public enum AttemptReading
{
    /// <summary>It has not been asked.</summary>
    None,

    /// <summary>Its answer was applied, so what still waits is unpaid and is voided.</summary>
    Unpaid,

    /// <summary>It is voided already, so there is nothing to call for.</summary>
    Voided
}

/// <summary>What the unit left to do: ask <see cref="Channel"/> about <see cref="Reference"/>, or nothing, with
/// neither set.</summary>
public sealed record AttemptStep(string? Channel, string? Reference);

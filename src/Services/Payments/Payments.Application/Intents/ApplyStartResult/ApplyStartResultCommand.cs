using Common.Application;
using Payments.Application.Provider;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.ApplyStartResult;

/// <summary>The second unit of an authorisation: records what the provider answered to Start.</summary>
public sealed record ApplyStartResultCommand(PaymentIntentId Payment, StartResult Answer)
    : ICommand<Result<StartApplied>>;

/// <summary>What the unit leaves its caller to raise once it has committed.</summary>
/// <param name="Unreturned">The fault for a person where money taken in one step was not returned (ADR-246).</param>
public sealed record StartApplied(string? Unreturned)
{
    public static StartApplied Recorded { get; } = new((string?)null);
}

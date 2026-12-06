using Common.Application;

namespace Payments.Application.Reconciliation.EndUnansweredChecks;

/// <summary>Ends the checks of a cancelled payment that still records no reference (ADR-253).</summary>
/// <remarks>Answers <see cref="ReconciliationOutcomes.Closed"/>, or <c>Stale</c> for an intent that moved on.</remarks>
public sealed record EndUnansweredChecksCommand(Guid OrderId) : ICommand<Result<string>>;

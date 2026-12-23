using Common.Application;
using Payments.Domain.Intents;

namespace Payments.Application.Reconciliation.EndUnansweredChecks;

/// <summary>Ends the checks of a cancelled payment that still records no reference (ADR-253).</summary>
/// <remarks>Answers <see cref="ReconciliationOutcomes.Closed"/>, or <c>Stale</c> for an intent that moved on.</remarks>
public sealed record EndUnansweredChecksCommand(PaymentIntentId Payment) : ICommand<Result<string>>;

using Common.Application;

namespace Payments.Application.Intents.EndAttempt;

/// <summary>Has an order's unpaid attempt ended, so that the next may take a new amount.</summary>
/// <remarks>It asks the provider with no unit open (ADR-235), so it opens none of its own (§6.3).</remarks>
public sealed record EndPaymentAttemptCommand(Guid OrderId, int Attempt) : ICommand<Result>, ISpansUnitsOfWork;

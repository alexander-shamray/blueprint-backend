using Common.Application;
using Payments.Application.Intents.StartPayment;
using Payments.Application.Provider;
using Payments.Application.Reconciliation.ApplyProviderStatus;
using Payments.Application.Reconciliation.EndUnansweredChecks;

namespace Payments.Application.Reconciliation.ReconcilePayment;

/// <summary>Asks the provider, then hands its answer to a unit of work; answers a reconciliation outcome.</summary>
/// <remarks>
/// It holds no repository, as ADR-235's <c>StartPaymentHandler</c> holds none: what it was handed may be stale
/// by the time the provider answers, and the unit that applies the answer reads the intent again under the lock.
/// </remarks>
public sealed class ReconcilePaymentHandler(IDispatcher dispatcher, IPaymentChannels channels)
    : ICommandHandler<ReconcilePaymentCommand, Result<string>>
{
    public async Task<Result<string>> HandleAsync(ReconcilePaymentCommand command, CancellationToken ct)
    {
        if (command.Reference is not { } reference)
        {
            // The process died between the commit and the call (ADR-235): the command that issued Start issues it
            // again under the same key, and applies the answer as it would have.
            Result<string> started = await dispatcher.SendAsync(
                new StartPaymentCommand(command.OrderId, command.Amount, command.Currency),
                ct);

            if (started.IsFailure)
                return started;

            // ADR-253: the last check ends what still records no reference, held or not; before it, a payment
            // that appears late is still found.
            if (command.Closing)
            {
                Result<string> ended = await dispatcher.SendAsync(new EndUnansweredChecksCommand(command.OrderId), ct);

                if (ended.IsFailure || ended.Value == ReconciliationOutcomes.Closed)
                    return ended;
            }

            return Result.Success(
                started.Value switch
                {
                    StartOutcomes.NothingHeld => ReconciliationOutcomes.Unheld,
                    StartOutcomes.Started => ReconciliationOutcomes.Restarted,

                    // Acknowledged: the intent took its answer between the claim and this check.
                    _ => ReconciliationOutcomes.Stale
                });
        }

        // A fault here leaves the intent as it was, and the claim backs the row off.
        ProviderPayment? answer = await channels.For(command.Channel).GetAsync(reference, ct);

        return await dispatcher.SendAsync(
            new ApplyProviderStatusCommand(command.OrderId, reference, answer, command.Closing),
            ct);
    }
}

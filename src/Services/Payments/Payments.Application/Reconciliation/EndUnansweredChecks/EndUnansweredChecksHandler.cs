using Common.Application;
using Payments.Application.Orders;
using Payments.Domain.Intents;

namespace Payments.Application.Reconciliation.EndUnansweredChecks;

/// <summary>Stops the checks under the order's lock, reading the intent again as every unit does (ADR-252).</summary>
public sealed class EndUnansweredChecksHandler(IPaymentOrderStore orders, IPaymentIntentRepository intents)
    : ICommandHandler<EndUnansweredChecksCommand, Result<string>>
{
    public async Task<Result<string>> HandleAsync(EndUnansweredChecksCommand command, CancellationToken ct)
    {
        // Held to commit, so an answer to Start that records a reference is seen here or sees the checks ended.
        await orders.LockAsync(command.Payment.Order, ct);

        PaymentIntent? intent = await intents.GetAsync(command.Payment, ct);
        bool ended =
            intent is { Status: PaymentIntentStatus.Cancelled, Reference: null } &&
            intent.StopChecking();

        return Result.Success(ended ? ReconciliationOutcomes.Closed : ReconciliationOutcomes.Stale);
    }
}

using Common.Application;
using Payments.Application.Orders;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Reconciliation.EndUnansweredChecks;

/// <summary>Stops the checks under the order's lock, reading the intent again as every unit does (ADR-252).</summary>
public sealed class EndUnansweredChecksHandler(IPaymentOrderStore orders, IPaymentIntentRepository intents)
    : ICommandHandler<EndUnansweredChecksCommand, Result<string>>
{
    public async Task<Result<string>> HandleAsync(EndUnansweredChecksCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);

        // Held to commit, so an answer to Start that records a reference is seen here or sees the checks ended.
        await orders.LockAsync(order, ct);

        bool ended =
            await intents.GetAsync(order, ct) is { Status: PaymentIntentStatus.Cancelled, Reference: null } intent &&
            intent.StopChecking();

        return Result.Success(ended ? ReconciliationOutcomes.Closed : ReconciliationOutcomes.Stale);
    }
}

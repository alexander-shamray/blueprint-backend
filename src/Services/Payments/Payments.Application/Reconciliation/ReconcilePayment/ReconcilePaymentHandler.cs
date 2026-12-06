using Common.Application;
using Payments.Application.Intents.StartPayment;
using Payments.Application.Provider;
using Payments.Application.Reconciliation.ApplyProviderStatus;
using Payments.Application.Reconciliation.EndUnansweredChecks;
using Payments.Application.Reconciliation.RecordLateReturn;
using Payments.Domain.Intents;

namespace Payments.Application.Reconciliation.ReconcilePayment;

/// <summary>Asks the provider, then hands its answer to a unit of work; answers a reconciliation outcome.</summary>
/// <remarks>
/// It holds no repository, as ADR-235's <c>StartPaymentHandler</c> holds none: what it was handed may be stale
/// by the time the provider answers, and the unit that applies the answer reads the intent again under the lock.
/// </remarks>
public sealed class ReconcilePaymentHandler(IDispatcher dispatcher, IPaymentChannels channels)
    : ICommandHandler<ReconcilePaymentCommand, Result<string>>
{
    /// <summary>The refusal recorded for a refund its provider took and later reported failed.</summary>
    public const string RefundFailed = "refund_failed";

    /// <summary>The refusal recorded where this service's refund stands and money is still held beside it.</summary>
    public const string RefundShort = "refund_short";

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
        IPaymentProvider provider = channels.For(command.Channel);
        ProviderPayment? answer = await provider.GetAsync(reference, ct);

        Result<string> applied = await dispatcher.SendAsync(
            new ApplyProviderStatusCommand(command.OrderId, reference, answer, command.Closing),
            ct);

        if (applied.IsFailure ||
            answer is null ||
            applied.Value is not (ReconciliationOutcomes.Late or ReconciliationOutcomes.ReturnOwed))
        {
            return applied;
        }

        // ADR-255: the report is committed, so a fault from here on leaves a check that finds the money again.
        return await ReturnAsync(provider, command.OrderId, answer, ct);
    }

    /// <summary>Undoes a payment its order's cancellation ended, with no unit open, and records the outcome.</summary>
    private async Task<Result<string>> ReturnAsync(
        IPaymentProvider provider,
        Guid orderId,
        ProviderPayment held,
        CancellationToken ct)
    {
        string? refusal = null;

        if (held.Status == ProviderPayment.Captured)
        {
            Guid refundId = RefundRequest.LateRefundId(orderId);

            ProviderRefund? own = held.Refunds.FirstOrDefault(r => r.RefundId == refundId);
            decimal back = held.Refunds.Where(r => r.Status != ProviderRefund.Failed).Sum(r => r.Amount);

            if (own is { Status: ProviderRefund.Failed })
            {
                // Sent again, a refund the provider took and then failed would be replayed as taken for ever.
                refusal = RefundFailed;
            }
            else if (held.Refunds.Any(r => r.Status == ProviderRefund.Accepted) &&
                (back >= held.CapturedAmount || own is not null))
            {
                return Result.Success(ReconciliationOutcomes.Returning);
            }
            else if (back < held.CapturedAmount && own is not null)
            {
                // Sent again for the shortfall, its id would replay the answer to the first amount.
                refusal = RefundShort;
            }
            else if (back < held.CapturedAmount)
            {
                // Less what a person already returned by hand, which is not returned twice.
                RefundResult refund = await provider.RefundAsync(
                    new RefundRequest(
                        refundId,
                        held.Reference,
                        held.CapturedAmount - back,
                        held.Currency,
                        DeclineReasons.OrderCancelled),
                    ct);

                if (refund is RefundResult.Accepted)
                    return Result.Success(ReconciliationOutcomes.Returning);

                refusal = (refund as RefundResult.Declined)?.Reason;
            }
        }
        else
        {
            await provider.VoidAsync(new VoidRequest(orderId, held.Reference, AfterCancellation: true), ct);
        }

        return await dispatcher.SendAsync(new RecordLateReturnCommand(orderId, held.Reference, refusal), ct);
    }
}

using Common.Application;
using Payments.Application.Intents.StartPayment;
using Payments.Application.Provider;
using Payments.Application.Refunds;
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

    /// <summary>The refusal recorded at each check after the one whose refund the provider refused (ADR-261).</summary>
    public const string RefundRefused = "refund_refused";

    /// <summary>The refusal recorded where this service's refund stands and money is still held beside it.</summary>
    public const string RefundShort = "refund_short";

    public async Task<Result<string>> HandleAsync(ReconcilePaymentCommand command, CancellationToken ct)
    {
        if (command.Reference is not { } reference)
        {
            // The process died between the commit and the call (ADR-235): the command that issued Start issues it
            // again under the same key, and applies the answer as it would have.
            Result<StartedPayment> started = await dispatcher.SendAsync(
                new StartPaymentCommand(command.Payment, command.Amount, command.Currency),
                ct);

            if (started.IsFailure)
                return Result.Failure<string>(started.Error);

            // ADR-417: recorded as owed back, so it is returned here as any late payment is, at the last check too.
            if (started.Value.Taken is { } taken)
                return await ReturnAsync(channels.For(command.Channel), command, taken, refused: false, ct);

            // ADR-253: the last check ends what still records no reference, held or not; before it, a payment
            // that appears late is still found.
            if (command.Closing)
            {
                Result<string> ended = await dispatcher.SendAsync(new EndUnansweredChecksCommand(command.Payment), ct);

                if (ended.IsFailure || ended.Value == ReconciliationOutcomes.Closed)
                    return ended;
            }

            return Result.Success(
                started.Value.Outcome switch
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
            new ApplyProviderStatusCommand(command.Payment, reference, answer, command.Closing),
            ct);

        if (applied.IsFailure ||
            answer is null ||
            applied.Value is not (
                ReconciliationOutcomes.Late or
                ReconciliationOutcomes.ReturnOwed or
                ReconciliationOutcomes.ReturnRefused))
        {
            return applied;
        }

        // ADR-255: the report is committed, so a fault from here on leaves a check that finds the money again.
        bool refused = applied.Value == ReconciliationOutcomes.ReturnRefused;
        return await ReturnAsync(provider, command, answer, refused, ct);
    }

    /// <summary>Undoes a payment its order's cancellation, its proposal's or a new price ended, and records the
    /// outcome.</summary>
    /// <remarks>No unit is open (ADR-255).</remarks>
    /// <param name="refused">The refund under this service's id has failed, so none is sent again.</param>
    private async Task<Result<string>> ReturnAsync(
        IPaymentProvider provider,
        ReconcilePaymentCommand command,
        ProviderPayment held,
        bool refused,
        CancellationToken ct)
    {
        PaymentIntentId payment = command.Payment;
        string? refusal = null;

        // ADR-258: this service's own refund as the provider holds it, which the unit below records as a row.
        LateRefund? late = null;

        if (held.Status == ProviderPayment.Captured)
        {
            Guid refundId = RefundIds.Late(payment, command.RefundIdKey);

            ProviderRefund? own = held.Refunds.FirstOrDefault(r => r.RefundId == refundId);
            decimal back = held.Refunds.Where(r => r.Status != ProviderRefund.Failed).Sum(r => r.Amount);

            if (own is not null)
                late = new LateRefund(own.Amount, held.Currency, own.Status);

            bool covered = back >= held.CapturedAmount;
            bool accepted = held.Refunds.Any(r => r.Status == ProviderRefund.Accepted);

            // ADR-261: whether the money is back is asked first, as a person returns what this refund could not.
            if (!covered && own is { Status: ProviderRefund.Failed })
            {
                // Sent again, a refund the provider took and then failed would be replayed as taken for ever.
                refusal = RefundFailed;
            }
            else if (accepted && (covered || own is not null))
            {
                return await InFlightAsync(payment, held.Reference, late, ct);
            }
            else if (!covered && own is not null)
            {
                // Sent again for the shortfall, its id would replay the answer to the first amount.
                refusal = RefundShort;
            }
            else if (!covered && refused)
            {
                // Sent again, its id would replay the refusal, or not match once a person has returned a part.
                refusal = RefundRefused;
            }
            else if (!covered)
            {
                // Less what a person already returned by hand, which is not returned twice.
                decimal owed = held.CapturedAmount - back;
                string reason = DeclineReasons.Ending(payment, command.EndedReason);
                RefundResult refund = await provider.RefundAsync(
                    new RefundRequest(refundId, held.Reference, owed, held.Currency, reason),
                    ct);

                if (refund is RefundResult.Accepted)
                {
                    return await InFlightAsync(
                        payment,
                        held.Reference,
                        new LateRefund(owed, held.Currency, ProviderRefund.Accepted),
                        ct);
                }

                refusal = (refund as RefundResult.Declined)?.Reason;
                late = new LateRefund(
                    owed,
                    held.Currency,
                    refusal is null ? ProviderRefund.Succeeded : ProviderRefund.Failed);
            }
        }
        else
        {
            await provider.VoidAsync(new VoidRequest(payment.Key, held.Reference, AfterCancellation: true), ct);
        }

        return await dispatcher.SendAsync(new RecordLateReturnCommand(payment, held.Reference, refusal, late), ct);
    }

    // Another's refund covering the money is no row of this service's, and needs no unit to say it is in flight.
    private async Task<Result<string>> InFlightAsync(
        PaymentIntentId payment,
        string reference,
        LateRefund? late,
        CancellationToken ct) =>
        late is null
            ? Result.Success(ReconciliationOutcomes.Returning)
            : await dispatcher.SendAsync(
                new RecordLateReturnCommand(payment, reference, null, late, InFlight: true),
                ct);
}

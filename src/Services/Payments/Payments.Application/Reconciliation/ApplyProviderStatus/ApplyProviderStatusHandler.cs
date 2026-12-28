using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Intents;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Application.Refunds;
using Payments.Domain.Intents;
using Payments.Domain.Notifications;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Application.Reconciliation.ApplyProviderStatus;

/// <summary>Moves an intent to what its provider holds, under the order's lock, as a notification would.</summary>
/// <remarks>
/// ADR-252: the answer goes through <see cref="ProviderVerdict"/> and writes no row of the notification log; a
/// second finds no check owed, unless money is still to go back. ADR-258: accepted refunds are settled here too.
/// </remarks>
public sealed class ApplyProviderStatusHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IRefundRepository refunds,
    TimeProvider clock,
    ILogger<ApplyProviderStatusHandler> log)
    : ICommandHandler<ApplyProviderStatusCommand, Result<string>>
{
    // §13.4's Information line for a business event, compiled once (CA1848, ADR-019); never the payer.
    private static readonly Action<ILogger, Guid, string, Exception?> Settled =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Information,
            new EventId(1, nameof(Settled)),
            "Payment for order {OrderId} was found {Status} at its provider; no notification had said so.");

    // An error: money a provider holds and this service does not account for is for a person to see.
    private static readonly Action<ILogger, Guid, string, string, Exception?> NotApplied =
        LoggerMessage.Define<Guid, string, string>(
            LogLevel.Error,
            new EventId(2, nameof(NotApplied)),
            "The provider holds the payment for order {OrderId} as {Status}, which was not applied: {Outcome}.");

    private static readonly Action<ILogger, Guid, Guid, RefundStatus, Exception?> RefundSettled =
        LoggerMessage.Define<Guid, Guid, RefundStatus>(
            LogLevel.Information,
            new EventId(3, nameof(RefundSettled)),
            "Refund {RefundId} of order {OrderId} was found {Status} at its provider; no notification had said so.");

    public async Task<Result<string>> HandleAsync(ApplyProviderStatusCommand command, CancellationToken ct)
    {
        OrderId order = command.Payment.Order;

        // Held to commit, so a cancellation, a notification and this answer are applied one after the other.
        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        IReadOnlyList<PaymentIntent> payments = await intents.ListAsync(order, ct);
        if (payments.FirstOrDefault(i => i.Id == command.Payment) is not { NextCheckAt: not null } intent ||
            !string.Equals(intent.Reference, command.Reference, StringComparison.Ordinal))
        {
            return Result.Success(ReconciliationOutcomes.Stale);
        }

        // ADR-258: a payment whose money was taken is checked for its refunds alone, and for nothing else.
        if (intent.Status is not (PaymentIntentStatus.Pending or PaymentIntentStatus.Cancelled))
            return Result.Success(await SettleRefundsAsync(intent, command.Answer, ct));

        // Whatever the provider answers: it cannot show money that went back another way.
        if (intent.SettleReturnedAttempt(clock.GetUtcNow()))
            return Result.Success(ReconciliationOutcomes.Returned);

        decimal? share = record?.TotalAmount is { } total
            ? await PaymentShares.OfAsync(intent, payments, record, total, refunds, ct)
            : null;

        string outcome = command.Answer is { } answer
            ? Apply(intent, answer, record, share, clock.GetUtcNow())
            : ReconciliationOutcomes.Unknown;

        if (outcome == ReconciliationOutcomes.ReturnOwed && await ReturnFailedAsync(intent, ct))
            outcome = ReconciliationOutcomes.ReturnRefused;

        if (outcome == ReconciliationOutcomes.Settled)
        {
            Settled(log, order.Value, command.Answer!.Status, null);
            OneStepCapture.Check(log, intent, record);
        }
        else if (outcome == ReconciliationOutcomes.Late || ReconciliationOutcomes.IsForAPerson(outcome))
            NotApplied(log, order.Value, command.Answer!.Status, outcome, null);

        // A cancelled payment's checks end at the last one, whatever it could not apply, unless money was found:
        // that is checked until it is back (ADR-255). A pending payment's end with its verdict.
        if (command.Closing &&
            intent.Status == PaymentIntentStatus.Cancelled &&
            outcome is not (
                ReconciliationOutcomes.Late or
                ReconciliationOutcomes.ReturnOwed or
                ReconciliationOutcomes.ReturnRefused) &&
            intent.StopChecking())
        {
            outcome = ReconciliationOutcomes.Closed;
        }

        return Result.Success(outcome);
    }

    /// <summary>Whether the refund that returns a late payment has failed, which its id would only replay.</summary>
    private async Task<bool> ReturnFailedAsync(PaymentIntent intent, CancellationToken ct)
    {
        RefundId late = new(RefundIds.Late(intent.Id, intent.RefundIdKey));
        return (await refunds.ListAsync(intent.Id, ct)).Any(r => r.Id == late && r.Status == RefundStatus.Failed);
    }

    /// <summary>Settles each accepted refund the provider's read shows settled; a notification never came.</summary>
    private async Task<string> SettleRefundsAsync(PaymentIntent intent, ProviderPayment? answer, CancellationToken ct)
    {
        IReadOnlyList<Refund> held = await refunds.ListAsync(intent.Id, ct);
        Refund[] accepted = [.. held.Where(r => r is { Kind: RefundKind.Refund, Status: RefundStatus.Accepted })];

        // Nothing is awaited: a notification settled the last one, or a pod of the release before left the check.
        if (accepted.Length == 0 ||
            intent.Status is not (PaymentIntentStatus.Captured or PaymentIntentStatus.Unreturned))
        {
            intent.StopChecking();
            return ReconciliationOutcomes.Stale;
        }

        if (answer is null)
            return ReconciliationOutcomes.Unknown;

        DateTimeOffset now = clock.GetUtcNow();
        string outcome = ReconciliationOutcomes.Pending;

        foreach (Refund refund in accepted)
        {
            // A refund the read does not show yet, or shows accepted, is asked about again at the loop's pace.
            if (answer.Refunds.FirstOrDefault(r => r.RefundId == refund.Id.Value) is not
                { Status: ProviderRefund.Succeeded or ProviderRefund.Failed } settled)
            {
                continue;
            }

            if (!RefundVerdict.SameMoney(refund, settled.Amount, answer.Currency))
            {
                NotApplied(log, intent.Order.Value, settled.Status, ReconciliationOutcomes.Mismatch, null);
                outcome = ReconciliationOutcomes.Mismatch;
                continue;
            }

            if (RefundVerdict.Settle(intent, held, refund, settled.Status == ProviderRefund.Succeeded, now))
            {
                RefundSettled(log, refund.Id.Value, intent.Order.Value, refund.Status, null);
                outcome = outcome == ReconciliationOutcomes.Mismatch ? outcome : ReconciliationOutcomes.Settled;
            }
        }

        return outcome;
    }

    private static decimal Returned(ProviderPayment answer) =>
        answer.Refunds.Where(r => r.Status != ProviderRefund.Failed).Sum(r => r.Amount);

    private static string Apply(
        PaymentIntent intent,
        ProviderPayment answer,
        PaymentOrderRecord? record,
        decimal? share,
        DateTimeOffset now)
    {
        ReportedPayment? reported = answer.Status switch
        {
            ProviderPayment.Authorised =>
                new(ProviderNotification.Authorised, answer.AuthorisedAmount, answer.Currency, null),

            // ADR-387: less what went back, so money a person already returned does not pay for the order.
            ProviderPayment.Captured =>
                new(ProviderNotification.Captured, answer.CapturedAmount - Returned(answer), answer.Currency, null),

            // A void this service did not ask for ends the payment as a decline does.
            ProviderPayment.Declined or ProviderPayment.Voided =>
                new(ProviderNotification.Declined, 0m, answer.Currency, null),
            _ => null
        };

        if (answer.Status == ProviderPayment.Pending)
            return ReconciliationOutcomes.Pending;

        if (reported is not { } report)
            return ReconciliationOutcomes.Conflict;

        bool ended = record?.EndedBecause(intent.Id) is not null;

        return ProviderVerdict.Apply(intent, report, ended, share, now) switch
        {
            NotificationOutcomes.Applied => ReconciliationOutcomes.Settled,
            NotificationOutcomes.Late => ReconciliationOutcomes.Late,
            NotificationOutcomes.Mismatch => ReconciliationOutcomes.Mismatch,
            NotificationOutcomes.Unapplied => ReconciliationOutcomes.Unapplied,

            // ADR-255: money a notification or an earlier check reported is still held, and its return still owed.
            NotificationOutcomes.Repeat when intent.OwesReturn && report.Kind != ProviderNotification.Declined =>
                ReconciliationOutcomes.ReturnOwed,

            // The provider no longer holds it: a person voided it there, or the authorisation lapsed.
            NotificationOutcomes.Repeat when intent.RecordReturnAfterCancellation(now) =>
                ReconciliationOutcomes.Returned,

            // The provider ended a payment the cancellation had already ended: nothing is left to learn.
            NotificationOutcomes.Repeat when intent.StopChecking() => ReconciliationOutcomes.Closed,
            _ => ReconciliationOutcomes.Conflict
        };
    }
}

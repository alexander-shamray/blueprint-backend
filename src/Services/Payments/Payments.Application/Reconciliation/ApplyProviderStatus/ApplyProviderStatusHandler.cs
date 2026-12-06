using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Intents;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Notifications;
using Payments.Domain.Orders;

namespace Payments.Application.Reconciliation.ApplyProviderStatus;

/// <summary>Moves an intent to what its provider holds, under the order's lock, as a notification would.</summary>
/// <remarks>
/// ADR-252: the answer goes through <see cref="ProviderVerdict"/>, and no row of the notification log is written,
/// since the provider named no event. A second answer finds no check owed, unless money is still to go back.
/// </remarks>
public sealed class ApplyProviderStatusHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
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

    public async Task<Result<string>> HandleAsync(ApplyProviderStatusCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);

        // Held to commit, so a cancellation, a notification and this answer are applied one after the other.
        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        if (await intents.GetAsync(order, ct) is not { NextCheckAt: not null } intent ||
            !string.Equals(intent.Reference, command.Reference, StringComparison.Ordinal))
        {
            return Result.Success(ReconciliationOutcomes.Stale);
        }

        // A pod of the release before settles an intent and leaves the check standing; no answer moves it now.
        if (intent.Status is not (PaymentIntentStatus.Pending or PaymentIntentStatus.Cancelled))
        {
            intent.StopChecking();
            return Result.Success(ReconciliationOutcomes.Stale);
        }

        string outcome = command.Answer is { } answer
            ? Apply(intent, answer, record is { IsCancelled: true }, clock.GetUtcNow())
            : ReconciliationOutcomes.Unknown;

        if (outcome == ReconciliationOutcomes.Settled)
            Settled(log, command.OrderId, command.Answer!.Status, null);
        else if (outcome == ReconciliationOutcomes.Late || ReconciliationOutcomes.IsForAPerson(outcome))
            NotApplied(log, command.OrderId, command.Answer!.Status, outcome, null);

        // A cancelled payment's checks end at the last one, whatever it could not apply, unless money was found:
        // that is checked until it is back (ADR-255). A pending payment's end with its verdict.
        if (command.Closing &&
            intent.Status == PaymentIntentStatus.Cancelled &&
            outcome is not (ReconciliationOutcomes.Late or ReconciliationOutcomes.ReturnOwed) &&
            intent.StopChecking())
        {
            outcome = ReconciliationOutcomes.Closed;
        }

        return Result.Success(outcome);
    }

    private static string Apply(PaymentIntent intent, ProviderPayment answer, bool orderCancelled, DateTimeOffset now)
    {
        ReportedPayment? reported = answer.Status switch
        {
            ProviderPayment.Authorised =>
                new(ProviderNotification.Authorised, answer.AuthorisedAmount, answer.Currency, null),
            ProviderPayment.Captured =>
                new(ProviderNotification.Captured, answer.CapturedAmount, answer.Currency, null),

            // A void this service did not ask for ends the payment as a decline does.
            ProviderPayment.Declined or ProviderPayment.Voided =>
                new(ProviderNotification.Declined, 0m, answer.Currency, null),
            _ => null
        };

        if (answer.Status == ProviderPayment.Pending)
            return ReconciliationOutcomes.Pending;

        if (reported is not { } report)
            return ReconciliationOutcomes.Conflict;

        return ProviderVerdict.Apply(intent, report, orderCancelled, now) switch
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

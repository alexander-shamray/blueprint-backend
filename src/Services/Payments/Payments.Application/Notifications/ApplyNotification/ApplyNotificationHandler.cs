using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Notifications;
using Payments.Domain.Orders;

namespace Payments.Application.Notifications.ApplyNotification;

/// <summary>Moves a pending intent to the verdict its channel reported, once, under the order's lock.</summary>
/// <remarks>
/// ADR-241: no provider is called here. The log is asked after the lock is taken, so two deliveries of one event
/// are applied one after the other and the second finds the first's row.
/// </remarks>
public sealed class ApplyNotificationHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IPaymentNotificationLog notifications,
    TimeProvider clock,
    ILogger<ApplyNotificationHandler> log)
    : ICommandHandler<ApplyNotificationCommand, Result<NotificationVerdict>>
{
    // §13.4's Information line for a business event, compiled once (CA1848, ADR-019); never the payer.
    private static readonly Action<ILogger, Guid, string, string, Exception?> Applied =
        LoggerMessage.Define<Guid, string, string>(
            LogLevel.Information,
            new EventId(1, nameof(Applied)),
            "Payment for order {OrderId} reported {Kind} by event {EventId}.");

    // An error: money a provider holds and this service does not account for is for a person to see.
    private static readonly Action<ILogger, Guid, string, string, string, Exception?> NotApplied =
        LoggerMessage.Define<Guid, string, string, string>(
            LogLevel.Error,
            new EventId(2, nameof(NotApplied)),
            "A report for order {OrderId}, event {EventId} of channel {Channel}, was not applied: {Outcome}.");

    public async Task<Result<NotificationVerdict>> HandleAsync(ApplyNotificationCommand command, CancellationToken ct)
    {
        ProviderNotification reported = command.Notification;

        // Before the lock, which is the order's: the reference is all a notification knows the payment by.
        if (await intents.FindOrderAsync(command.Channel, reported.Reference, ct) is not { } order)
            return Result.Success(NotificationVerdict.UnknownReference);

        // Held to commit, so a cancellation, Start's answer and this event are applied one after the other.
        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        if (await notifications.HoldsAsync(command.Channel, reported.EventId, ct))
            return Result.Success(NotificationVerdict.Taken);

        PaymentIntent intent = await intents.GetAsync(order, ct)
            ?? throw new InvariantViolationException($"A reference was found for {order}, which has no intent.");

        DateTimeOffset now = clock.GetUtcNow();
        string outcome = Apply(intent, reported, record is { IsCancelled: true }, now);

        if (outcome == NotificationOutcomes.Applied)
            Applied(log, order.Value, reported.Kind, reported.EventId, null);
        else if (outcome is NotificationOutcomes.Mismatch or NotificationOutcomes.Conflict or NotificationOutcomes.Late)
            NotApplied(log, order.Value, reported.EventId, command.Channel, outcome, null);

        notifications.Add(
            new PaymentNotification(
                command.Channel,
                reported.EventId,
                order,
                reported.Reference,
                reported.Kind,
                reported.Amount,
                reported.Currency,
                reported.OccurredAt,
                now,
                outcome));

        return Result.Success(NotificationVerdict.Taken);
    }

    private static string Apply(
        PaymentIntent intent,
        ProviderNotification reported,
        bool orderCancelled,
        DateTimeOffset now) =>
        (intent.Status, reported.Kind) switch
        {
            // A refund has no identity to settle yet, and its outcome is not the intent's.
            (_, ProviderNotification.RefundSucceeded or ProviderNotification.RefundFailed) =>
                NotificationOutcomes.Unapplied,

            // The cancellation raised the verdict (ADR-049); money reported after it is for a person.
            (PaymentIntentStatus.Cancelled, ProviderNotification.Authorised or ProviderNotification.Captured) =>
                intent.ReportPaidAfterCancellation(now) ? NotificationOutcomes.Late : NotificationOutcomes.Conflict,

            (PaymentIntentStatus.Cancelled, ProviderNotification.Declined) => NotificationOutcomes.Repeat,

            // ADR-245: the cancellation voided this authorisation, so a capture of it is money taken after the void.
            (PaymentIntentStatus.Authorised, ProviderNotification.Captured) when orderCancelled =>
                intent.ReportCapturedAfterVoid(now) ? NotificationOutcomes.Late : NotificationOutcomes.Conflict,

            // No report records money taken in one step until capture exists; only Start's answer does (ADR-246).
            (_, ProviderNotification.Captured) => NotificationOutcomes.Unapplied,

            (PaymentIntentStatus.Pending, ProviderNotification.Authorised) when !SameMoney(intent, reported) =>
                NotificationOutcomes.Mismatch,

            (PaymentIntentStatus.Pending, ProviderNotification.Authorised) =>
                intent.Authorise(intent.Reference!, now)
                    ? NotificationOutcomes.Applied
                    : NotificationOutcomes.Conflict,

            (PaymentIntentStatus.Pending, ProviderNotification.Declined) =>
                intent.Decline(reported.Reason ?? DeclineReasons.DeclinedByProvider, now)
                    ? NotificationOutcomes.Applied
                    : NotificationOutcomes.Conflict,

            (PaymentIntentStatus.Authorised, ProviderNotification.Authorised) => NotificationOutcomes.Repeat,
            (PaymentIntentStatus.Declined, ProviderNotification.Declined) => NotificationOutcomes.Repeat,

            _ => NotificationOutcomes.Conflict
        };

    // The currency first: an amount is rounded at its own currency's exponent, and the reported one may be unknown.
    private static bool SameMoney(PaymentIntent intent, ProviderNotification reported) =>
        string.Equals(intent.Currency, reported.Currency, StringComparison.Ordinal) &&
        PaymentAmounts.AtExponent(intent.Amount, intent.Currency) ==
        PaymentAmounts.AtExponent(reported.Amount, intent.Currency);
}

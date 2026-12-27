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

namespace Payments.Application.Notifications.ApplyNotification;

/// <summary>Moves an intent, or settles a refund, as its channel reported, once, under the order's lock.</summary>
/// <remarks>
/// ADR-241: no provider is called here. The log is asked after the lock is taken, so two deliveries of one event
/// are applied one after the other and the second finds the first's row.
/// </remarks>
public sealed class ApplyNotificationHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IPaymentNotificationLog notifications,
    IRefundRepository refunds,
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
    private static readonly Action<ILogger, Guid, string, string, string, Exception?> ForAPerson =
        LoggerMessage.Define<Guid, string, string, string>(
            LogLevel.Error,
            new EventId(2, nameof(ForAPerson)),
            "A report for order {OrderId}, event {EventId} of channel {Channel}, needs a person: {Outcome}.");

    // ADR-323: kept above what the order came to, and only a person refunds money collected on delivery (ADR-271).
    private static readonly Action<ILogger, Guid, decimal, decimal, Exception?> CollectedAboveTotal =
        LoggerMessage.Define<Guid, decimal, decimal>(
            LogLevel.Error,
            new EventId(3, nameof(CollectedAboveTotal)),
            "Order {OrderId} was collected {Collected} on delivery, above the {Total} due.");

    public async Task<Result<NotificationVerdict>> HandleAsync(ApplyNotificationCommand command, CancellationToken ct)
    {
        ProviderNotification reported = command.Notification;

        // Before the lock, which is the order's: the reference is all a notification knows the payment by.
        if (await intents.FindAsync(command.Channel, reported.Reference, ct) is not { } payment)
            return Result.Success(NotificationVerdict.UnknownReference);

        OrderId order = payment.Order;

        // Held to commit, so a cancellation, Start's answer and this event are applied one after the other.
        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        if (await notifications.HoldsAsync(command.Channel, reported.EventId, ct))
            return Result.Success(NotificationVerdict.Taken);

        IReadOnlyList<PaymentIntent> payments = await intents.ListAsync(order, ct);
        PaymentIntent intent = payments.FirstOrDefault(i => i.Id == payment)
            ?? throw new InvariantViolationException($"A reference was found for {payment}, which has no intent.");

        DateTimeOffset now = clock.GetUtcNow();
        bool pending = intent.Status == PaymentIntentStatus.Pending;
        bool onDelivery = intent.Status == PaymentIntentStatus.OnDelivery;
        decimal? share = record?.TotalAmount is { } total
            ? await PaymentShares.OfAsync(intent, payments, record, total, refunds, ct)
            : null;

        // ADR-258: a refund's event names the refund, and settles that row and never the intent's status.
        string outcome = reported.Kind is ProviderNotification.RefundSucceeded or ProviderNotification.RefundFailed
            ? RefundVerdict.Apply(
                intent,
                await refunds.ListAsync(payment, ct),
                reported.RefundId,
                reported.Kind,
                reported.Amount,
                reported.Currency,
                now)
            : ProviderVerdict.Apply(
                intent,
                new ReportedPayment(reported.Kind, reported.Amount, reported.Currency, reported.Reason),
                record?.EndedBecause(payment) is not null,
                share,
                now);

        if (outcome == NotificationOutcomes.Applied)
            Applied(log, order.Value, reported.Kind, reported.EventId, null);
        else if (outcome is NotificationOutcomes.Mismatch or NotificationOutcomes.Conflict or NotificationOutcomes.Late)
            ForAPerson(log, order.Value, reported.EventId, command.Channel, outcome, null);

        if (pending)
            OneStepCapture.Check(log, intent, record);

        if (onDelivery && outcome == NotificationOutcomes.Applied &&
            share is { } due && intent.CapturedAmount is { } collected &&
            collected > PaymentAmounts.AtExponent(due, intent.Currency))
        {
            CollectedAboveTotal(log, order.Value, collected, due, null);
        }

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
}

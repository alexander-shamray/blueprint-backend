using Common.Application;
using Microsoft.Extensions.Logging;
using Notifications.Application.Delivery;
using Notifications.Application.Preferences;
using Notifications.Application.Records;
using Notifications.Application.Rendering;

namespace Notifications.Application.Intake;

/// <summary>Writes the notice an event owes and, if it names a customer, the order record, at once (§6.3).</summary>
/// <remarks>
/// It calls nothing outside this service's database, so no fault it meets is a wait (ADR-052); a repeated arrival
/// returns, and a value failing <see cref="InboundValues"/> is dropped and logged by member (§13.4).
/// </remarks>
public sealed class RecordNotificationHandler(
    INotificationRepository notifications,
    IOrderRecordRepository orders,
    DeliveryChannels channels,
    IConsentJournal journal,
    RequiredPairs required,
    TimeProvider clock,
    ILogger<RecordNotificationHandler> log)
    : ICommandHandler<RecordNotificationCommand, Result>
{
    // CA1848 (ADR-019); ids and member names only, never a value another service wrote.
    private static readonly Action<ILogger, string, Guid, string, Exception?> Dropped =
        LoggerMessage.Define<string, Guid, string>(
            LogLevel.Warning,
            new EventId(1, nameof(Dropped)),
            "Dropped {Member} of event {EventId} for {TemplateKey}: it failed the intake's check and was dropped.");

    private static readonly Action<ILogger, Guid, string, string, Exception?> AlreadyOwed =
        LoggerMessage.Define<Guid, string, string>(
            LogLevel.Information,
            new EventId(2, nameof(AlreadyOwed)),
            "Event {EventId} already owes {TemplateKey} by {Channel}; a redelivery past the inbox records nothing.");

    private static readonly Action<ILogger, Guid, Exception?> CancellationKept =
        LoggerMessage.Define<Guid>(
            LogLevel.Information,
            new EventId(3, nameof(CancellationKept)),
            "Order {OrderId} is already recorded cancelled; the first cancellation stands.");

    public async Task<Result> HandleAsync(RecordNotificationCommand command, CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow();
        Guid orderId = command.Parameters.OrderId;
        IReadOnlyList<string> owed = await OwedAsync(command, ct);

        // Nothing at all of a customer who asked for no reminder, the record included (ADR-364).
        if (owed.Count == 0)
            return Result.Success();

        // Before the notice, and idempotent, so a redelivery that finds the notice still completes the record.
        if (command.Order is OrderFact order)
            await RecordOrderAsync(command, orderId, order, now, ct);

        string? parameters = null;

        // One notice per channel, each asked alone, so a redelivery after the push channel was named still writes it.
        foreach (string channel in owed)
        {
            if (await notifications.ExistsAsync(command.EventId, command.TemplateKey, channel, ct))
            {
                AlreadyOwed(log, command.EventId, command.TemplateKey, channel, null);
                continue;
            }

            parameters ??= ParametersFormat.Write(Checked(command));
            notifications.Add(
                Notification.Pending(
                    command.EventId,
                    command.CorrelationId,
                    command.TemplateKey,
                    channel,
                    orderId,
                    parameters,
                    now));
        }

        return Result.Success();
    }

    /// <summary>Every channel for a service message; for any other, those its customer has on now (ADR-364).</summary>
    /// <remarks>The send asks again, so a withdrawal between the two is honoured (ADR-120).</remarks>
    private async Task<IReadOnlyList<string>> OwedAsync(RecordNotificationCommand command, CancellationToken ct)
    {
        if (ConsentVocabulary.IsService(command.TemplateKey))
            return channels.All;

        if (command.Order is not OrderFact { CustomerId: Guid customer })
            throw new InvalidOperationException($"{command.TemplateKey} is opt-in, and its event names no customer.");

        List<string> on = [];

        foreach (string channel in channels.All)
        {
            ConsentPair pair = new(command.TemplateKey, channel);

            if (ConsentRules.StateOf(pair, required, await journal.NewestAsync(customer, pair, ct)).OptedIn)
                on.Add(channel);
        }

        return on;
    }

    private async Task RecordOrderAsync(
        RecordNotificationCommand command,
        Guid orderId,
        OrderFact order,
        DateTimeOffset now,
        CancellationToken ct)
    {
        // An event cannot occur after it is recorded, so a forward-dated OccurredAt never widens what the check
        // skips (ADR-139).
        DateTimeOffset sourced = command.Parameters.OccurredAt < now ? command.Parameters.OccurredAt : now;
        OrderRecord? record = await orders.GetHeldAsync(orderId, order.CustomerId, ct);

        if (record is null)
        {
            record = OrderRecord.For(
                orderId,
                order.CustomerId,
                now,
                order.ErasedUnder,
                sourced);
            orders.Add(record);
        }
        else
        {
            record.Sourced(sourced);
        }

        if (order.Cancellation is not OrderCancellation cancellation)
            return;

        string? reason = Kept(command, nameof(OrderCancellation.Reason), cancellation.Reason, InboundValues.Code);
        string? origin = Kept(command, nameof(OrderCancellation.Origin), cancellation.Origin, InboundValues.Code);

        // Set once and never cleared: the tombstone a late OrderPlaced finds and leaves alone (ADR-049).
        if (!record.Cancel(reason, origin, cancellation.At))
            CancellationKept(log, orderId, null);
    }

    private NotificationParameters Checked(RecordNotificationCommand command)
    {
        NotificationParameters given = command.Parameters;

        return given with
        {
            Currency = Kept(command, nameof(given.Currency), given.Currency, InboundValues.Currency),
            TrackingNumber = Kept(
                command,
                nameof(given.TrackingNumber),
                given.TrackingNumber,
                InboundValues.TrackingNumber),
            CancelReason = Kept(command, nameof(given.CancelReason), given.CancelReason, InboundValues.Code),
        };
    }

    private string? Kept(RecordNotificationCommand command, string member, string? given, Func<string?, string?> check)
    {
        string? kept = check(given);

        if (given is not null && kept is null)
            Dropped(log, member, command.EventId, command.TemplateKey, null);

        return kept;
    }
}

using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Intents;
using Payments.Application.Provider;
using Payments.Application.Refunds;
using Payments.Application.Refunds.RefundPayment;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Application.Orders.RecordOrderAmended;

/// <summary>Takes an amendment's total and refunds what captures keep above it, a payment a unit (ADR-372).</summary>
/// <remarks>
/// Under the order's lock, as a capture and a cancellation are, so each sees the total the other left. The refund is
/// called inside the unit, and <see cref="RefundRequest.AmendmentRefundId"/> makes a retried unit a replay.
/// </remarks>
public sealed class RecordOrderAmendedHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IRefundRepository refunds,
    IPaymentChannels channels,
    TimeProvider clock,
    ILogger<RecordOrderAmendedHandler> log)
    : ICommandHandler<RecordOrderAmendedCommand, Result<AmendedReturn?>>
{
    // An error: goods left for less than the order now comes to, and nothing here may take more (ADR-322).
    private static readonly Action<ILogger, Guid, int, decimal, decimal, Exception?> AboveCaptured =
        LoggerMessage.Define<Guid, int, decimal, decimal>(
            LogLevel.Error,
            new EventId(1, nameof(AboveCaptured)),
            "Order {OrderId} was amended at revision {Revision} to {Total}, above the {Kept} its payments keep: " +
            "amended_above_capture.");

    // An error: money the amendment took off the order is not going back, which is for a person (ADR-258).
    private static readonly Action<ILogger, Guid, int, string, Exception?> NotReturned =
        LoggerMessage.Define<Guid, int, string>(
            LogLevel.Error,
            new EventId(2, nameof(NotReturned)),
            "Order {OrderId} was amended at revision {Revision} after its capture, and the refund was refused: " +
            "{Reason}.");

    public async Task<Result<AmendedReturn?>> HandleAsync(RecordOrderAmendedCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);

        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        // Whatever the revision: one passed still says that its supplement is part of the order (ADR-372).
        if (command.Supplement is { } applied)
        {
            await orders.ApplySupplementAsync(new PaymentIntentId(order, applied), command.Revision, ct);
            record = await orders.LockAsync(order, ct);
        }

        // A revision passed changes nothing: delivered late, it would undo the later one. The same one again only
        // finishes the refunds a fault between two units left, which each row's id keeps from being made twice.
        if (record?.Revision > command.Revision)
        {
            // ADR-387: the later total was settled without a supplement already taken, so it is settled again with it;
            // one still held is taken for no more than that total leaves (ADR-373).
            PaymentIntent? late = command.Supplement is { } sequence
                ? await intents.GetAsync(new PaymentIntentId(order, sequence), ct)
                : null;

            if (late is not { Status: PaymentIntentStatus.Captured } ||
                record is not { TotalAmount: { } later, Currency: { } currency })
            {
                return Done;
            }

            command = command with { Revision = record.Revision.Value, TotalAmount = later, Currency = currency };
        }

        bool known = record?.Revision == command.Revision;
        if (!known)
            await orders.RecordAmendedAsync(order, command.Revision, command.TotalAmount, command.Currency, ct);

        // Before a capture the record is all there is, and the capture takes its total. A cancellation has returned
        // everything taken, so nothing is left to set right.
        if (record is null or { IsCancelled: true })
            return Done;

        // ADR-387: a supplement may be taken before its amendment is applied, and is no part of this total until then.
        PaymentIntent[] payments =
        [
            .. (await intents.ListAsync(order, ct))
                .Where(i => i.Status != PaymentIntentStatus.Captured || record.Counts(i.Id))
        ];

        if (!payments.Any(i => i.Status == PaymentIntentStatus.Captured))
            return Done;

        decimal owed = command.Next?.Owed ?? await OwedAsync(command, record, payments, known, ct);

        // The newest first, so what the customer agreed to last is what goes back first.
        foreach (PaymentIntent payment in payments
            .Where(i => i.Status == PaymentIntentStatus.Captured)
            .Where(i => command.Next is null || i.Sequence <= command.Next.Sequence)
            .OrderByDescending(i => i.Sequence))
        {
            if (owed <= 0m)
                return Done;

            IReadOnlyList<Refund> held = await refunds.ListAsync(payment.Id, ct);
            RefundId id = new(RefundRequest.AmendmentRefundId(payment.RefundIdKey, command.Revision));

            // One that failed is with a person, so no other payment returns it in its place.
            if (held.FirstOrDefault(r => r.Id == id) is { } made)
            {
                owed -= made.Status == RefundStatus.Failed ? made.Amount : 0m;
                continue;
            }

            decimal part = Math.Min(owed, Refund.Refundable(payment, held));
            if (part <= 0m)
                continue;

            owed -= part;

            // A unit changes one payment, so the next one's part is the next unit's.
            if (await ReturnAsync(payment, id, part, command.Revision, ct) && owed > 0m && payment.Sequence > 0)
                return Result.Success<AmendedReturn?>(new AmendedReturn(payment.Sequence - 1, owed));
        }

        return Done;
    }

    private static Result<AmendedReturn?> Done => Result.Success<AmendedReturn?>(null);

    /// <summary>What the payments keep, or are still to take, above the amended total.</summary>
    private async Task<decimal> OwedAsync(
        RecordOrderAmendedCommand command,
        PaymentOrderRecord record,
        IReadOnlyList<PaymentIntent> payments,
        bool known,
        CancellationToken ct)
    {
        decimal kept = 0m;
        decimal total = PaymentAmounts.AtExponent(command.TotalAmount, command.Currency);

        foreach (PaymentIntent payment in payments)
        {
            if (payment.Status == PaymentIntentStatus.Captured)
            {
                kept += Refund.Refundable(payment, await refunds.ListAsync(payment.Id, ct));
                continue;
            }

            bool toTake = payment.CaptureFailedAt is null &&
                payment.Status is PaymentIntentStatus.Authorised or PaymentIntentStatus.OnDelivery;

            if (toTake && record.Counts(payment.Id))
                kept += await PaymentShares.OfAsync(payment, payments, record, total, refunds, ct);
        }

        if (total > kept && !known)
            AboveCaptured(log, command.OrderId, command.Revision, total, kept, null);

        return kept - total;
    }

    /// <summary>Asks for one payment's part back, and answers whether its provider was asked.</summary>
    private async Task<bool> ReturnAsync(
        PaymentIntent captured,
        RefundId id,
        decimal owed,
        int revision,
        CancellationToken ct)
    {
        Guid order = captured.Order.Value;

        // No caller can work the id out (ADR-325); a refund holding it all the same is not replayed as this one.
        if (await refunds.GetAsync(id, ct) is not null)
        {
            NotReturned(log, order, revision, RefundErrors.IdInUse.Code, null);
            return false;
        }

        IPaymentProvider provider = channels.For(captured.Channel);

        if (owed < captured.CapturedAmount && !(await provider.CapabilitiesAsync(ct)).PartialRefund)
        {
            NotReturned(log, order, revision, RefundErrors.PartialUnsupported.Code, null);
            return false;
        }

        DateTimeOffset now = clock.GetUtcNow();
        Refund refund = Refund.Requested(
            id,
            captured.Id,
            captured.Reference!,
            owed,
            captured.Currency,
            DeclineReasons.OrderAmended,
            now);

        RefundResult answer = await provider.RefundAsync(
            new RefundRequest(id.Value, refund.Reference, owed, captured.Currency, DeclineReasons.OrderAmended),
            ct);

        // Accepted is a row a notification or a check settles; declined is a failed one, and a review.
        refunds.Add(refund);
        RefundAnswers.Record(refund, answer, captured, now);

        if (refund.Status == RefundStatus.Failed)
            NotReturned(log, order, revision, refund.FailureReason!, null);

        return true;
    }
}

using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Provider;
using Payments.Application.Refunds;
using Payments.Application.Refunds.RefundPayment;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Application.Orders.RecordOrderAmended;

/// <summary>Takes an amendment's total and refunds what the capture keeps above it (ADR-322).</summary>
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
    : ICommandHandler<RecordOrderAmendedCommand, Result>
{
    // An error: goods left for less than the order now comes to, and nothing here may take more (ADR-322).
    private static readonly Action<ILogger, Guid, int, decimal, decimal, Exception?> AboveCaptured =
        LoggerMessage.Define<Guid, int, decimal, decimal>(
            LogLevel.Error,
            new EventId(1, nameof(AboveCaptured)),
            "Order {OrderId} was amended at revision {Revision} to {Total}, above the {Kept} its capture kept: " +
            "amended_above_capture.");

    // An error: money the amendment took off the order is not going back, which is for a person (ADR-258).
    private static readonly Action<ILogger, Guid, int, string, Exception?> NotReturned =
        LoggerMessage.Define<Guid, int, string>(
            LogLevel.Error,
            new EventId(2, nameof(NotReturned)),
            "Order {OrderId} was amended at revision {Revision} after its capture, and the refund was refused: " +
            "{Reason}.");

    public async Task<Result> HandleAsync(RecordOrderAmendedCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);

        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        // A revision passed changes nothing: delivered late, it would undo the later one.
        if (record?.Revision >= command.Revision)
            return Result.Success();

        await orders.RecordAmendedAsync(order, command.Revision, command.TotalAmount, command.Currency, ct);

        // Before the capture the record is all there is, and the capture takes its total. A cancellation has
        // returned everything taken, so nothing is left to set right.
        PaymentIntent? intent = await intents.GetAsync(order, ct);
        if (record is { IsCancelled: true } ||
            intent is not { Status: PaymentIntentStatus.Captured, Reference: { } reference, CapturedAmount: { } taken })
        {
            return Result.Success();
        }

        IReadOnlyList<Refund> held = await refunds.ListAsync(order, ct);
        decimal kept = Refund.Refundable(intent, held);
        decimal total = PaymentAmounts.AtExponent(command.TotalAmount, intent.Currency);

        if (total > kept)
            AboveCaptured(log, order.Value, command.Revision, total, kept, null);

        if (total >= kept)
            return Result.Success();

        return await ReturnAsync(intent, reference, taken, kept - total, command.Revision, ct);
    }

    private async Task<Result> ReturnAsync(
        PaymentIntent captured,
        string reference,
        decimal taken,
        decimal owed,
        int revision,
        CancellationToken ct)
    {
        RefundId id = new(RefundRequest.AmendmentRefundId(captured.RefundIdKey, revision));

        // No caller can work the id out (ADR-324); a refund holding it all the same is not replayed as this one.
        if (await refunds.GetAsync(id, ct) is not null)
        {
            NotReturned(log, captured.Id.Value, revision, RefundErrors.IdInUse.Code, null);
            return Result.Success();
        }

        IPaymentProvider provider = channels.For(captured.Channel);

        if (owed < taken && !(await provider.CapabilitiesAsync(ct)).PartialRefund)
        {
            NotReturned(log, captured.Id.Value, revision, RefundErrors.PartialUnsupported.Code, null);
            return Result.Success();
        }

        DateTimeOffset now = clock.GetUtcNow();
        Refund refund = Refund.Requested(
            id,
            captured.Id,
            reference,
            owed,
            captured.Currency,
            DeclineReasons.OrderAmended,
            now);

        RefundResult answer = await provider.RefundAsync(
            new RefundRequest(id.Value, reference, owed, captured.Currency, DeclineReasons.OrderAmended),
            ct);

        // Accepted is a row a notification or a check settles; declined is a failed one, and a review.
        refunds.Add(refund);
        RefundAnswers.Record(refund, answer, captured, now);

        if (refund.Status == RefundStatus.Failed)
            NotReturned(log, captured.Id.Value, revision, refund.FailureReason!, null);

        return Result.Success();
    }
}

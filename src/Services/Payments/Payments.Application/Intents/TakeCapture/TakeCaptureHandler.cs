using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Application.Refunds;
using Payments.Application.Refunds.RefundPayment;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Application.Intents.TakeCapture;

/// <summary>Captures an authorised payment under the order's lock, by the status it finds (ADR-257).</summary>
/// <remarks>
/// Called inside the unit, as a cancellation's void is (ADR-070, ADR-218): <see cref="CaptureRequest"/>'s key
/// makes a retried unit a replay. A fault is no decline: it leaves the handler and the bus redelivers.
/// </remarks>
public sealed class TakeCaptureHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IRefundRepository refunds,
    IPaymentChannels channels,
    TimeProvider clock,
    ILogger<TakeCaptureHandler> log)
    : ICommandHandler<TakeCaptureCommand, Result<CaptureOutcome>>
{
    // §13.4's Information line for a business event, compiled once (CA1848, ADR-019); never the payer.
    private static readonly Action<ILogger, Guid, string, Exception?> Captured =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Information,
            new EventId(1, nameof(Captured)),
            "Payment for order {OrderId} captured as {Reference}.");

    // An error: the order may be on its way with its money not taken, which is for a person (ADR-257).
    private static readonly Action<ILogger, Guid, string, string, Exception?> NotCaptured =
        LoggerMessage.Define<Guid, string, string>(
            LogLevel.Error,
            new EventId(2, nameof(NotCaptured)),
            "The capture for order {OrderId} of payment {Reference} failed: {Reason}.");

    // An error: the whole hold was taken for an amended order and the difference is not going back (ADR-322).
    private static readonly Action<ILogger, Guid, string, string, Exception?> NotReturned =
        LoggerMessage.Define<Guid, string, string>(
            LogLevel.Error,
            new EventId(3, nameof(NotReturned)),
            "Order {OrderId} was amended below its hold, captured whole as {Reference}, and the difference was " +
            "not refunded: {Reason}.");

    public async Task<Result<CaptureOutcome>> HandleAsync(TakeCaptureCommand command, CancellationToken ct)
    {
        OrderId order = command.Payment.Order;

        // First, and held to commit, so a cancellation, a report and a second capture each see what this left.
        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        IReadOnlyList<PaymentIntent> payments = await intents.ListAsync(order, ct);
        PaymentIntent? intent = payments.FirstOrDefault(i => i.Id == command.Payment);

        // An amendment before the despatch leaves everything held for it (ADR-373).
        if (command.AfterDespatch && record is not { IsDispatched: true })
            return Result.Success(new CaptureOutcome(intent?.Channel ?? "", CaptureOutcome.Unchanged));

        // The second trigger, a dispatch after an adopter's amount or the reverse, takes nothing. A despatch returns
        // what an amended order's capture kept above its total; an amendment returns its own (ADR-402).
        if (intent is { Status: PaymentIntentStatus.Captured })
        {
            if (command is { Amount: null, AfterDespatch: false } && record is not null)
                await ReturnExcessAsync(intent, payments, record, ct);

            return Ended(CaptureOutcome.Unchanged);
        }

        // ADR-271: a dispatch takes nothing that is due on delivery, and an amount asked for is not one collected.
        if (intent is { Status: PaymentIntentStatus.OnDelivery })
        {
            return command.Amount is null
                ? Ended(CaptureOutcome.Unchanged)
                : Result.Failure<CaptureOutcome>(CaptureErrors.CollectedOnDelivery);
        }

        if (intent is not { Status: PaymentIntentStatus.Authorised })
            return Refused(CaptureErrors.NoAuthorisation);

        // The key would replay the refusal, and the failure is already with a person.
        if (intent.CaptureFailedAt is not null)
            return Ended(CaptureOutcome.Unchanged);

        DateTimeOffset now = clock.GetUtcNow();

        // What ended the payment voided it and left the intent authorised (ADR-245, ADR-372): nothing is held.
        if (record?.EndedBecause(intent.Id) is not null)
        {
            if (intent.RecordCaptureFailure(CaptureErrors.AuthorisationVoided, now))
                NotCaptured(log, order.Value, intent.Reference!, CaptureErrors.AuthorisationVoided, null);

            return Ended(CaptureOutcome.Voided);
        }

        if (command.Currency is { } currency && !string.Equals(currency, intent.Currency, StringComparison.Ordinal))
            return Result.Failure<CaptureOutcome>(CaptureErrors.CurrencyMismatch);

        decimal amount = command.Amount ??
            (record?.TotalAmount is { } total
                ? await PaymentShares.OfAsync(intent, payments, record, total, refunds, ct)
                : intent.Amount);

        // An amendment later than the one that applied this supplement may have been handled first, and has been
        // refunded out of what was taken: what is kept already is not taken twice, by the despatch either (ADR-373).
        if (command.Amount is null && record?.TotalAmount is { } due)
            amount = Math.Clamp(due - await KeptAsync(payments.Where(i => record.Counts(i.Id)), ct), 0m, amount);

        if (amount > intent.Amount)
            return Refused(CaptureErrors.AboveAuthorised);

        IPaymentProvider provider = channels.For(intent.Channel);

        // Asked only for a lower amount, so a capture of everything held costs one call.
        ProviderCapabilities? can = amount < intent.Amount ? await provider.CapabilitiesAsync(ct) : null;

        // ADR-322: a despatch after an amendment takes the whole hold where the channel takes no part, and the
        // difference goes back as the amendment's refund; an amount a caller asks for is refused as it was.
        decimal taking = amount;
        if (can is { PartialCapture: false })
        {
            if (command.Amount is not null)
                return Result.Failure<CaptureOutcome>(CaptureErrors.PartialUnsupported);

            taking = intent.Amount;
        }

        CaptureResult answer = await provider.CaptureAsync(
            new CaptureRequest(intent.Id.Key, intent.Reference!, taking, intent.Currency),
            ct);

        if (answer is CaptureResult.Declined declined)
        {
            if (intent.RecordCaptureFailure(declined.Reason, now))
                NotCaptured(log, order.Value, intent.Reference!, declined.Reason, null);

            return Ended(CaptureOutcome.Declined);
        }

        // Asked for before the capture is recorded, whose event says how much of it is going back (ADR-399).
        (Refund Refund, RefundResult Answer)? returned = taking > amount
            ? await ReturnAmendedAsync(intent, record?.Revision ?? 0, taking - amount, can!.PartialRefund, now, ct)
            : null;
        decimal returning = returned is { Answer: not RefundResult.Declined } back ? back.Refund.Amount : 0m;

        if (intent.Capture(taking, now, returning))
            Captured(log, order.Value, intent.Reference!, null);

        if (returned is { } asked)
            RecordReturned(intent, asked.Refund, asked.Answer, now);

        return Ended(CaptureOutcome.Captured);

        Result<CaptureOutcome> Ended(string outcome) =>
            Result.Success(new CaptureOutcome(intent.Channel, outcome, StillToTake()));

        // A despatch still takes the supplements where a rule refuses the first payment (ADR-372).
        Result<CaptureOutcome> Refused(Error error) =>
            command.Amount is null && StillToTake() is { } owed
                ? Result.Success(
                    new CaptureOutcome(
                        payments.First(i => i.Sequence == owed[0]).Channel, CaptureOutcome.Unchanged, owed, error))
                : Result.Failure<CaptureOutcome>(error);

        // One captured for an amended order is visited too: what it keeps above its share is still to go back.
        int[]? StillToTake()
        {
            if (command.Payment.IsSupplement)
                return null;

            bool returns = record?.Revision is not null && !command.AfterDespatch;

            int[] owed =
            [
                .. payments
                    .Where(i =>
                        i.Id.IsSupplement &&
                        (i is { Status: PaymentIntentStatus.Authorised, CaptureFailedAt: null } ||
                            (returns && i.Status == PaymentIntentStatus.Captured)) &&
                        record?.Counts(i.Id) == true)
                    .Select(i => i.Sequence)
            ];

            return owed.Length == 0 ? null : owed;
        }
    }

    /// <summary>What the captured ones of the payments keep, less what went back or is on its way.</summary>
    private async Task<decimal> KeptAsync(IEnumerable<PaymentIntent> payments, CancellationToken ct)
    {
        decimal kept = 0m;

        foreach (PaymentIntent taken in payments.Where(i => i.Status == PaymentIntentStatus.Captured))
            kept += Refund.Refundable(taken, await refunds.ListAsync(taken.Id, ct));

        return kept;
    }

    /// <summary>Returns what a captured payment keeps above its share of an amended total.</summary>
    /// <remarks>
    /// The provider's report may record a whole-hold capture whose own unit faulted, and asks for no refund. Unless
    /// an amendment or a refund came between, it asks as that unit did, and a refund made is replayed (ADR-402).
    /// </remarks>
    private async Task ReturnExcessAsync(
        PaymentIntent captured,
        IReadOnlyList<PaymentIntent> payments,
        PaymentOrderRecord record,
        CancellationToken ct)
    {
        if (record is not { Revision: { } revision, TotalAmount: { } total } || !record.Counts(captured.Id))
            return;

        decimal due = PaymentAmounts.AtExponent(total, captured.Currency);
        PaymentIntent[] counted = [.. payments.Where(i => record.Counts(i.Id))];

        // Never more than the order's payments keep and are still to take above its total, whoever refunded them.
        decimal over = await KeptAsync(counted, ct) - due;

        foreach (PaymentIntent toTake in counted.Where(i =>
            i.CaptureFailedAt is null &&
            i.Status is PaymentIntentStatus.Authorised or PaymentIntentStatus.OnDelivery))
        {
            over += await PaymentShares.OfAsync(toTake, payments, record, due, refunds, ct);
        }

        decimal own = await KeptAsync([captured], ct) -
            await PaymentShares.OfAsync(captured, payments, record, due, refunds, ct);
        decimal excess = Math.Min(own, over);

        if (excess <= 0m || await IsReturningAsync(captured, counted, revision, ct))
            return;

        ProviderCapabilities channel = await channels.For(captured.Channel).CapabilitiesAsync(ct);

        // Only a hold is captured whole for less: what was collected on delivery is a person's to return (ADR-323).
        if (!channel.HoldBeforeCapture)
            return;

        bool returnable = channel.PartialRefund || excess == captured.CapturedAmount;
        DateTimeOffset now = clock.GetUtcNow();

        try
        {
            if (await ReturnAmendedAsync(captured, revision, excess, returnable, now, ct) is { } asked)
                RecordReturned(captured, asked.Refund, asked.Answer, now);
        }
        catch (PaymentMismatchException ex)
        {
            // The faulted unit asked for another amount: no retry mends it, and supplements wait (ADR-402).
            NotReturned(log, captured.Order.Value, captured.Reference!, RefundErrors.IdInUse.Code, ex);
        }
    }

    /// <summary>Whether this revision's refund was asked of the payment, or of a newer one: the amendment returns
    /// the newest first, a unit each, and is still on its way to this one (ADR-372).</summary>
    private async Task<bool> IsReturningAsync(
        PaymentIntent captured,
        IEnumerable<PaymentIntent> counted,
        int revision,
        CancellationToken ct)
    {
        foreach (PaymentIntent payment in counted.Where(i => i.Sequence >= captured.Sequence))
        {
            RefundId id = new(RefundRequest.AmendmentRefundId(payment.RefundIdKey, revision));

            if ((await refunds.ListAsync(payment.Id, ct)).Any(r => r.Id == id))
                return true;
        }

        return false;
    }

    private void RecordReturned(PaymentIntent captured, Refund refund, RefundResult answer, DateTimeOffset now)
    {
        refunds.Add(refund);
        RefundAnswers.Record(refund, answer, captured, now);

        if (refund.Status == RefundStatus.Failed)
            NotReturned(log, captured.Order.Value, captured.Reference!, refund.FailureReason!, null);
    }

    /// <summary>Asks for the difference back; null where it cannot be asked for.</summary>
    private async Task<(Refund Refund, RefundResult Answer)?> ReturnAmendedAsync(
        PaymentIntent captured,
        int revision,
        decimal owed,
        bool partialRefund,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (!partialRefund)
        {
            NotReturned(log, captured.Order.Value, captured.Reference!, RefundErrors.PartialUnsupported.Code, null);
            return null;
        }

        RefundId id = new(RefundRequest.AmendmentRefundId(captured.RefundIdKey, revision));

        // No caller can work the id out (ADR-325); a refund holding it all the same is not replayed as this one.
        if (await refunds.GetAsync(id, ct) is not null)
        {
            NotReturned(log, captured.Order.Value, captured.Reference!, RefundErrors.IdInUse.Code, null);
            return null;
        }

        Refund refund = Refund.Requested(
            id,
            captured.Id,
            captured.Reference!,
            owed,
            captured.Currency,
            DeclineReasons.OrderAmended,
            now);

        RefundResult answer = await channels.For(captured.Channel).RefundAsync(
            new RefundRequest(id.Value, captured.Reference!, owed, captured.Currency, DeclineReasons.OrderAmended),
            ct);

        return (refund, answer);
    }
}

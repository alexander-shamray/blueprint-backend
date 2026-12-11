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
        OrderId order = new(command.OrderId);

        // First, and held to commit, so a cancellation, a report and a second capture each see what this left.
        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        PaymentIntent? intent = await intents.GetAsync(order, ct);

        // The second trigger, a dispatch after an adopter's amount or the reverse, changes nothing.
        if (intent is { Status: PaymentIntentStatus.Captured })
            return Ended(intent, CaptureOutcome.Unchanged);

        // ADR-271: a dispatch takes nothing that is due on delivery, and an amount asked for is not one collected.
        if (intent is { Status: PaymentIntentStatus.OnDelivery })
        {
            return command.Amount is null
                ? Ended(intent, CaptureOutcome.Unchanged)
                : Result.Failure<CaptureOutcome>(CaptureErrors.CollectedOnDelivery);
        }

        if (intent is not { Status: PaymentIntentStatus.Authorised })
            return Result.Failure<CaptureOutcome>(CaptureErrors.NoAuthorisation);

        // The key would replay the refusal, and the failure is already with a person.
        if (intent.CaptureFailedAt is not null)
            return Ended(intent, CaptureOutcome.Unchanged);

        DateTimeOffset now = clock.GetUtcNow();

        // The cancellation voided this authorisation and left the intent authorised (ADR-245): nothing is held.
        if (record is { IsCancelled: true })
        {
            if (intent.RecordCaptureFailure(CaptureErrors.AuthorisationVoided, now))
                NotCaptured(log, order.Value, intent.Reference!, CaptureErrors.AuthorisationVoided, null);

            return Ended(intent, CaptureOutcome.Voided);
        }

        if (command.Currency is { } currency && !string.Equals(currency, intent.Currency, StringComparison.Ordinal))
            return Result.Failure<CaptureOutcome>(CaptureErrors.CurrencyMismatch);

        decimal amount = command.Amount ?? record?.TotalAmount ?? intent.Amount;

        if (amount > intent.Amount)
            return Result.Failure<CaptureOutcome>(CaptureErrors.AboveAuthorised);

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
            new CaptureRequest(order.Value, intent.Reference!, taking, intent.Currency),
            ct);

        if (answer is CaptureResult.Declined declined)
        {
            if (intent.RecordCaptureFailure(declined.Reason, now))
                NotCaptured(log, order.Value, intent.Reference!, declined.Reason, null);

            return Ended(intent, CaptureOutcome.Declined);
        }

        if (intent.Capture(taking, now))
            Captured(log, order.Value, intent.Reference!, null);

        if (taking > amount)
            await ReturnAmendedAsync(intent, record?.Revision ?? 0, taking - amount, can!.PartialRefund, now, ct);

        return Ended(intent, CaptureOutcome.Captured);
    }

    private async Task ReturnAmendedAsync(
        PaymentIntent captured,
        int revision,
        decimal owed,
        bool partialRefund,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (!partialRefund)
        {
            NotReturned(log, captured.Id.Value, captured.Reference!, RefundErrors.PartialUnsupported.Code, null);
            return;
        }

        RefundId id = new(RefundRequest.AmendmentRefundId(captured.RefundIdKey, revision));

        // No caller can work the id out (ADR-325); a refund holding it all the same is not replayed as this one.
        if (await refunds.GetAsync(id, ct) is not null)
        {
            NotReturned(log, captured.Id.Value, captured.Reference!, RefundErrors.IdInUse.Code, null);
            return;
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

        refunds.Add(refund);
        RefundAnswers.Record(refund, answer, captured, now);

        if (refund.Status == RefundStatus.Failed)
            NotReturned(log, captured.Id.Value, captured.Reference!, refund.FailureReason!, null);
    }

    private static Result<CaptureOutcome> Ended(PaymentIntent intent, string outcome) =>
        Result.Success(new CaptureOutcome(intent.Channel, outcome));
}

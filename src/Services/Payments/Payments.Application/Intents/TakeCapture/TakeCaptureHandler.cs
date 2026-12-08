using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Intents.TakeCapture;

/// <summary>Captures an authorised payment under the order's lock, by the status it finds (ADR-257).</summary>
/// <remarks>
/// Called inside the unit, as a cancellation's void is (ADR-070, ADR-218): <see cref="CaptureRequest"/>'s key
/// makes a retried unit a replay. A fault is no decline: it leaves the handler and the bus redelivers.
/// </remarks>
public sealed class TakeCaptureHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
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

    public async Task<Result<CaptureOutcome>> HandleAsync(TakeCaptureCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);

        // First, and held to commit, so a cancellation, a report and a second capture each see what this left.
        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        PaymentIntent? intent = await intents.GetAsync(order, ct);

        // The second trigger, a dispatch after an adopter's amount or the reverse, changes nothing.
        if (intent is { Status: PaymentIntentStatus.Captured })
            return Ended(intent, CaptureOutcome.Unchanged);

        // ADR-270: a dispatch takes nothing that is due on delivery, and an amount asked for is not one collected.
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
        if (amount < intent.Amount && !(await provider.CapabilitiesAsync(ct)).PartialCapture)
            return Result.Failure<CaptureOutcome>(CaptureErrors.PartialUnsupported);

        CaptureResult answer = await provider.CaptureAsync(
            new CaptureRequest(order.Value, intent.Reference!, amount, intent.Currency),
            ct);

        if (answer is CaptureResult.Declined declined)
        {
            if (intent.RecordCaptureFailure(declined.Reason, now))
                NotCaptured(log, order.Value, intent.Reference!, declined.Reason, null);

            return Ended(intent, CaptureOutcome.Declined);
        }

        if (intent.Capture(amount, now))
            Captured(log, order.Value, intent.Reference!, null);

        return Ended(intent, CaptureOutcome.Captured);
    }

    private static Result<CaptureOutcome> Ended(PaymentIntent intent, string outcome) =>
        Result.Success(new CaptureOutcome(intent.Channel, outcome));
}

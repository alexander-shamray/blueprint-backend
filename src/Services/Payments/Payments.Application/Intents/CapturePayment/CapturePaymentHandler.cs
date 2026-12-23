using Common.Application;
using Payments.Application.Intents.TakeCapture;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Intents.CapturePayment;

/// <summary>Has each payment's capture taken in a unit of its own, then counts what it committed (ADR-261).</summary>
/// <remarks>A unit that throws is counted by none of this: the bus redelivers, and §9.8 pages past that.</remarks>
public sealed class CapturePaymentHandler(IDispatcher dispatcher, CaptureMetrics metrics)
    : ICommandHandler<CapturePaymentCommand, Result>
{
    public async Task<Result> HandleAsync(CapturePaymentCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);
        Result<CaptureOutcome> first = await TakeAsync(
            new TakeCaptureCommand(
                PaymentIntentId.First(order), command.Amount, command.Currency, command.AfterDespatch),
            ct);

        if (first.IsFailure || command.Amount is not null)
            return first;

        // Each lists only what is still to capture, so a redelivery finishes what a fault between two units left.
        Result result = first.Value.Refused is { } refused ? Result.Failure(refused) : first;
        foreach (int sequence in first.Value.Supplements ?? [])
        {
            Result<CaptureOutcome> supplement = await TakeAsync(
                new TakeCaptureCommand(new PaymentIntentId(order, sequence), null, null, command.AfterDespatch),
                ct);

            if (supplement.IsFailure)
                result = supplement;
        }

        return result;
    }

    private async Task<Result<CaptureOutcome>> TakeAsync(TakeCaptureCommand command, CancellationToken ct)
    {
        Result<CaptureOutcome> taken = await dispatcher.SendAsync(command, ct);

        if (taken.IsSuccess && taken.Value.Outcome != CaptureOutcome.Unchanged)
            metrics.Count(taken.Value.Channel, taken.Value.Outcome);

        return taken;
    }
}

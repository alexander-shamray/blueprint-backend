using Common.Application;
using Payments.Application.Intents.TakeCapture;
using Payments.Application.Refunds;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Intents.CapturePayment;

/// <summary>Has each payment's capture taken in a unit of its own, counts what it committed (ADR-261), and asks for
/// the refunds those units saved.</summary>
/// <remarks>A unit that throws is counted by none of this: the bus redelivers, and §9.8 pages past that.</remarks>
public sealed class CapturePaymentHandler(IDispatcher dispatcher, CaptureMetrics metrics)
    : ICommandHandler<CapturePaymentCommand, Result>
{
    public async Task<Result> HandleAsync(CapturePaymentCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);
        Result<CaptureOutcome> first = await TakeAsync(
            new TakeCaptureCommand(
                PaymentIntentId.First(order),
                command.Amount,
                command.Currency,
                command.AfterDespatch),
            ct);

        if (command.Amount is not null)
            return first;

        // Each lists what is still to capture or return from, so a redelivery finishes what a faulted unit left.
        CaptureOutcome? taken = first.IsSuccess ? first.Value : null;
        Result result = taken?.Refused is { } refused ? Result.Failure(refused) : first;
        foreach (int sequence in taken?.Supplements ?? [])
        {
            Result<CaptureOutcome> supplement = await TakeAsync(
                new TakeCaptureCommand(new PaymentIntentId(order, sequence), null, null, command.AfterDespatch),
                ct);

            if (supplement.IsFailure)
                result = supplement;
        }

        // Once every capture is taken, so a refund the provider refuses keeps no money waiting (ADR-406).
        await SavedRefunds.AskAsync(dispatcher, command.OrderId, ct);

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

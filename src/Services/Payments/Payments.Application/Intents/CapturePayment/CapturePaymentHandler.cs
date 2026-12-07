using Common.Application;
using Payments.Application.Intents.TakeCapture;

namespace Payments.Application.Intents.CapturePayment;

/// <summary>Has the capture taken in a unit of its own, then counts what it committed (ADR-261).</summary>
/// <remarks>A unit that throws is counted by none of this: the bus redelivers, and §9.8 pages past that.</remarks>
public sealed class CapturePaymentHandler(IDispatcher dispatcher, CaptureMetrics metrics)
    : ICommandHandler<CapturePaymentCommand, Result>
{
    public async Task<Result> HandleAsync(CapturePaymentCommand command, CancellationToken ct)
    {
        Result<CaptureOutcome> taken = await dispatcher.SendAsync(
            new TakeCaptureCommand(command.OrderId, command.Amount, command.Currency),
            ct);

        if (taken.IsSuccess && taken.Value.Outcome != CaptureOutcome.Unchanged)
            metrics.Count(taken.Value.Channel, taken.Value.Outcome);

        return taken;
    }
}

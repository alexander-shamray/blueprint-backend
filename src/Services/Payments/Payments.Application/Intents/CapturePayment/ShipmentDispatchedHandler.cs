using Common.Application;
using Common.Contracts.Shipping.V1;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders.RecordOrderDispatched;

namespace Payments.Application.Intents.CapturePayment;

/// <summary>A dispatched order's money is taken: the total held in Payments' own record of it (ADR-257).</summary>
/// <remarks>Beside the saga, which has finalised by then and takes no part (§9.6).</remarks>
public sealed class ShipmentDispatchedHandler(IDispatcher dispatcher, ILogger<ShipmentDispatchedHandler> log)
    : IIntegrationEventHandler<ShipmentDispatched>
{
    // An error: goods left and nothing here can take their money. The saga's order makes it unreachable.
    private static readonly Action<ILogger, Guid, string, Exception?> NothingToCapture =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Error,
            new EventId(1, nameof(NothingToCapture)),
            "Order {OrderId} was dispatched and its payment could not be captured: {ErrorCode}.");

    public async Task HandleAsync(ShipmentDispatched integrationEvent, CancellationToken ct)
    {
        // First, so an amendment that applies a supplement meanwhile is seen by this capture or sees the despatch.
        await dispatcher.SendAsync(
            new RecordOrderDispatchedCommand(integrationEvent.OrderId, integrationEvent.OccurredAt),
            ct);

        Result captured = await dispatcher.SendAsync(
            new CapturePaymentCommand(integrationEvent.OrderId, null, null),
            ct);

        // A refusal is not retried, as CommandConsumer retries none (§9.8); no redelivery would change it.
        if (captured.IsFailure)
            NothingToCapture(log, integrationEvent.OrderId, captured.Error.Code, null);
    }
}

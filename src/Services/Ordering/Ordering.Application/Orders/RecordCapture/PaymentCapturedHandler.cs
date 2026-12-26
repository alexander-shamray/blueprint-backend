using Common.Application;
using Common.Contracts.Payments.V1;

namespace Ordering.Application.Orders.RecordCapture;

/// <summary>§3.2's subscription: money was taken, so what an amendment takes off is no longer held (ADR-398).</summary>
public sealed class PaymentCapturedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<PaymentCaptured>
{
    // The Result is dropped, as CommandConsumer drops one (§9.8): an order this service lacks is no retry's to find.
    public async Task HandleAsync(PaymentCaptured integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(new RecordCaptureCommand(integrationEvent.OrderId), ct);
}

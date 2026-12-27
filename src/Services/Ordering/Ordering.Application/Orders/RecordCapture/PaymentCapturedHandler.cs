using Common.Application;
using Common.Contracts.Payments.V1;

namespace Ordering.Application.Orders.RecordCapture;

/// <summary>§3.2's subscription: money was taken, and only what was kept of it is held (ADR-398, ADR-410).</summary>
public sealed class PaymentCapturedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<PaymentCaptured>
{
    // The Result is dropped, as CommandConsumer drops one (§9.8): an order this service lacks is no retry's to find.
    public async Task HandleAsync(PaymentCaptured integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new RecordCaptureCommand(
                integrationEvent.OrderId,
                integrationEvent.Sequence ?? 0,
                integrationEvent.Amount - (integrationEvent.Returning ?? 0m)),
            ct);
}

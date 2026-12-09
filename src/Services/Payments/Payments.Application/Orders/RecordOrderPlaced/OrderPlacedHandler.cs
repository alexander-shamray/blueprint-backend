using Common.Application;
using Common.Contracts.Ordering.V1;
using Payments.Application.Orders.EndErasedOrder;
using Payments.Application.Privacy;
using V2 = Common.Contracts.Ordering.V2;

namespace Payments.Application.Orders.RecordOrderPlaced;

/// <summary>§3.2's subscription: the payer arrives here, never on <c>AuthorisePayment</c> (ADR-028).</summary>
/// <remarks>
/// Dispatches, so the write runs in the transaction <see cref="IPaymentOrderStore"/> requires. Asked after that unit
/// commits, so an erasure at any moment finds the record or is seen (ADR-097).
/// </remarks>
public sealed class OrderPlacedHandler(IDispatcher dispatcher, IErasedSubjects erased)
    : IIntegrationEventHandler<OrderPlaced>,
      IIntegrationEventHandler<V2.OrderPlaced>
{
    public Task HandleAsync(OrderPlaced integrationEvent, CancellationToken ct) =>
        RecordAsync(
            new RecordOrderPlacedCommand(
                integrationEvent.OrderId,
                integrationEvent.CustomerId,
                integrationEvent.TotalAmount,
                integrationEvent.Currency,
                integrationEvent.OccurredAt,
                integrationEvent.ErasedUnder ?? []),
            ct);

    // The total, as the saga asks for it still: the two change to the authorisation amount together (ADR-281).
    public Task HandleAsync(V2.OrderPlaced integrationEvent, CancellationToken ct) =>
        RecordAsync(
            new RecordOrderPlacedCommand(
                integrationEvent.OrderId,
                integrationEvent.CustomerId,
                integrationEvent.TotalAmount,
                integrationEvent.Currency,
                integrationEvent.OccurredAt,
                integrationEvent.ErasedUnder),
            ct);

    private async Task RecordAsync(RecordOrderPlacedCommand placed, CancellationToken ct)
    {
        await dispatcher.SendAsync(placed, ct);

        if (await erased.IsErasedAsync(placed.CustomerId, placed.ErasedUnder, placed.PlacedAt, ct))
            await dispatcher.SendAsync(new EndErasedOrderCommand(placed.OrderId, placed.CustomerId), ct);
    }
}

using Common.Application;
using Common.Contracts.Ordering.V2;
using Payments.Application.Orders.EndErasedOrder;
using Payments.Application.Privacy;

namespace Payments.Application.Orders.RecordOrderPlaced;

/// <summary>§3.2's subscription: the payer arrives here, never on <c>AuthorisePayment</c> (ADR-028).</summary>
/// <remarks>
/// Dispatches, so the write runs in the transaction <see cref="IPaymentOrderStore"/> requires. Asked after that unit
/// commits, so an erasure at any moment finds the record or is seen (ADR-097).
/// </remarks>
public sealed class OrderPlacedHandler(IDispatcher dispatcher, IErasedSubjects erased)
    : IIntegrationEventHandler<OrderPlaced>
{
    // Both: the saga asks for the authorisation amount, and the despatch captures the total (ADR-315).
    public async Task HandleAsync(OrderPlaced integrationEvent, CancellationToken ct)
    {
        RecordOrderPlacedCommand placed = new(
            integrationEvent.OrderId,
            integrationEvent.CustomerId,
            integrationEvent.TotalAmount,
            integrationEvent.AuthorisationAmount,
            integrationEvent.Currency,
            integrationEvent.OccurredAt,
            integrationEvent.ErasedUnder,
            integrationEvent.PaymentChannel);

        await dispatcher.SendAsync(placed, ct);

        if (await erased.IsErasedAsync(placed.CustomerId, placed.ErasedUnder, placed.PlacedAt, ct))
            await dispatcher.SendAsync(new EndErasedOrderCommand(placed.OrderId, placed.CustomerId), ct);
    }
}

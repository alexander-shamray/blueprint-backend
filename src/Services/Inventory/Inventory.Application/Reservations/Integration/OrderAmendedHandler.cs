using Common.Application;
using Common.Contracts.Ordering.V2;
using Inventory.Application.Reservations.Amend;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;

namespace Inventory.Application.Reservations.Integration;

/// <summary>§3.2's derivation, ADR-320's decision: an amendment moves a held reservation to what was packed.</summary>
public sealed class OrderAmendedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderAmended>
{
    public async Task HandleAsync(OrderAmended integrationEvent, CancellationToken ct)
    {
        // A replacement puts one product on two lines of the order, and a reservation holds a product once.
        ReservationLine[] lines =
        [
            .. integrationEvent.Lines
                .GroupBy(l => l.ProductId)
                .Select(g => new ReservationLine(
                    new ProductId(g.Key),
                    g.Sum(l => l.Quantity),
                    // At most one of its lines has a quantity, and the goods are where that one is (ADR-358).
                    g.MaxBy(l => l.Quantity)!.LocationId is { } location ? new LocationId(location) : null))
        ];

        await dispatcher.SendAsync(
            new AmendReservationCommand(integrationEvent.OrderId, integrationEvent.Revision, lines),
            ct);
    }
}

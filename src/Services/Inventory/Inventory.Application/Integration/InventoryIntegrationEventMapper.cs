using Common.Application;
using Common.Contracts.Inventory.V1;
using Common.Domain;
using Inventory.Domain.Reservations.Events;
using Inventory.Domain.Stock.Events;
using V2 = Common.Contracts.Inventory.V2;

namespace Inventory.Application.Integration;

/// <summary>§9.3's allow-list: a domain event not in <see cref="Registry"/> never reaches the bus (§5.5).</summary>
internal sealed class InventoryIntegrationEventMapper : IIntegrationEventMapper
{
    // §3.2's Publishes column, one entry per fact.
    private static readonly Dictionary<Type, Func<IDomainEvent, object>> Registry = new()
    {
        [typeof(StockLevelChangedDomainEvent)] = e => ToContract((StockLevelChangedDomainEvent)e),
        [typeof(StockReservedDomainEvent)] = e => ToContract((StockReservedDomainEvent)e),
        [typeof(StockReservationFailedDomainEvent)] = e => ToContract((StockReservationFailedDomainEvent)e),
        [typeof(StockReleasedDomainEvent)] = e => ToContract((StockReleasedDomainEvent)e),
        [typeof(StockMoveFailedDomainEvent)] = e => ToContract((StockMoveFailedDomainEvent)e)
    };

    public IReadOnlyList<object> Map(IReadOnlyList<IDomainEvent> domainEvents)
    {
        List<object> mapped = [];

        foreach (IDomainEvent domainEvent in domainEvents)
        {
            if (!Registry.TryGetValue(domainEvent.GetType(), out Func<IDomainEvent, object>? map))
                continue;                       // Unregistered → local-only. Not an error.

            mapped.Add(map(domainEvent));       // Registered and throwing → fails the command.
        }

        return mapped;
    }

    // The correlation is the product, which Catalog's projection keys on; version 2 alone (ADR-282).
    private static V2.StockLevelChanged ToContract(StockLevelChangedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.ProductId.Value,
        OccurredAt = e.OccurredAt,
        ProductId = e.ProductId.Value,
        QuantityAvailable = e.Available,
        LocationId = e.LocationId.Value,
        LocationAvailable = e.LocationAvailable
    };

    // A reservation event correlates on its order, which §9.6's saga is keyed on.
    private static StockReserved ToContract(StockReservedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Lines =
        [
            .. e.Lines.Select(l => new ReservedLine(
                l.ProductId.Value,
                l.Quantity,
                // Reservation.Reserve refuses a line held nowhere, so this is a fault, not an answer to publish.
                l.LocationId?.Value ??
                    throw new InvalidOperationException($"Product {l.ProductId} is reserved at no location.")))
        ]
    };

    private static StockReservationFailed ToContract(StockReservationFailedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        UnavailableProductIds = [.. e.UnavailableProductIds.Select(p => p.Value)]
    };

    private static StockReleased ToContract(StockReleasedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value
    };

    private static StockMoveFailed ToContract(StockMoveFailedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Revision = e.Revision,
        Lines =
        [
            .. e.Lines.Select(l => new Common.Contracts.Inventory.V1.UnmovedLine(
                l.ProductId.Value,
                l.Asked.Value,
                l.HeldAt.Value))
        ]
    };
}

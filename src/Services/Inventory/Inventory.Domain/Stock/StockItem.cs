using Common.Domain;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock.Events;

namespace Inventory.Domain.Stock;

/// <summary>A product's stock: its batches and commitments at each location, and its sum over enabled ones.</summary>
/// <remarks>
/// Only the ledger's statements move it (§7.3), since a batch's sellable-until is read on the database's clock; it is
/// loaded to announce the level a statement left, and its row's lock orders a product's changes (ADR-318).
/// </remarks>
public sealed class StockItem : AggregateRoot<ProductId>
{
    private readonly List<LocationStock> _locations = [];
    private readonly List<StockBatch> _batches = [];

    /// <summary>Over enabled locations, sellable on hand less committed, as the last statement left it.</summary>
    public decimal Available { get; private set; }

    /// <summary>The ledger's stamp, monotonic per product: each level event's <c>OccurredAt</c>.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<LocationStock> Locations => _locations.AsReadOnly();

    public IReadOnlyList<StockBatch> Batches => _batches.AsReadOnly();

    private StockItem() { }

    private StockItem(ProductId id, decimal available, DateTimeOffset updatedAt)
    {
        Id = id;
        Available = available;
        UpdatedAt = updatedAt;
    }

    internal static StockItem Rehydrate(ProductId product, decimal available, DateTimeOffset updatedAt) =>
        new(product, available, updatedAt);

    /// <summary>Raises the level a ledger statement wrote to this row; the row already holds it.</summary>
    public void Announce(ReservedLevel level)
    {
        if (level.ProductId != Id)
            throw new DomainException("A level is announced by its own product's stock.");

        Raise(
            new StockLevelChangedDomainEvent(
                Id,
                level.Available,
                level.LocationId,
                level.LocationAvailable,
                level.UpdatedAt));
    }

    /// <summary>Raises that an import left the location short; the row it wrote holds by how much.</summary>
    public void AnnounceShortfall(LocationId location, DateTimeOffset now) =>
        Raise(new ImportShortfallDomainEvent(Id, location, now));
}

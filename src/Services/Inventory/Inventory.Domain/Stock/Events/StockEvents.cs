using Common.Domain;
using Inventory.Domain.Locations;

namespace Inventory.Domain.Stock.Events;

/// <summary>§3.2's <c>StockLevelChanged</c>: a level, not a delta, so a redelivery cannot double-count.</summary>
public sealed record StockLevelChangedDomainEvent(
    ProductId ProductId,
    decimal Available,
    LocationId LocationId,
    decimal LocationAvailable,
    DateTimeOffset OccurredAt) : IDomainEvent;

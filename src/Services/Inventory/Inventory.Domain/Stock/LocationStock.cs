using Inventory.Domain.Locations;

namespace Inventory.Domain.Stock;

/// <summary>
/// What a location has committed of a product: the quantity of its reservation lines there that are neither released
/// nor fulfilled, moved by §7.3's statements alone.
/// </summary>
public sealed record LocationStock(LocationId LocationId, decimal Committed);

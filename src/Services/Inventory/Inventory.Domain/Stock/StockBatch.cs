using Inventory.Domain.Locations;

namespace Inventory.Domain.Stock;

/// <summary>A count of a product at a location, of one batch, or of none where the code is empty.</summary>
/// <param name="Expiry">The last instant the goods may be sold; absent for goods that do not expire.</param>
/// <param name="SellableUntil">
/// After it the batch counts towards no availability: the expiry less the product's margin, worked out by the sender.
/// </param>
public sealed record StockBatch(
    LocationId LocationId,
    string BatchCode,
    decimal OnHand,
    DateTimeOffset? Expiry,
    DateTimeOffset? SellableUntil)
{
    /// <summary>The code of stock that has no batch, which is all stock set by hand.</summary>
    public const string NoBatch = "";

    public const int MaxBatchCodeLength = 64;

    /// <summary>Far above any shelf, so a product's sum over many batches still fits its column.</summary>
    public const decimal MaxOnHand = 1_000_000_000m;
}

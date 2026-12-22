using Catalog.Application.Products.Imports;
using Catalog.Domain.Products;

namespace Catalog.Application.Products.ImportProducts;

/// <summary>A product as the system that owns it states it, each member whole.</summary>
/// <param name="ForSale">Nullable, as is every member an omission of must be a 400 and not a value.</param>
/// <param name="Deleted">True suspends the product, whatever the record's other members say or omit.</param>
public sealed record ProductRecord(
    string ExternalId,
    string? AccountingName,
    string? Unit,
    IReadOnlyList<string>? Barcodes,
    bool? ForSale,
    bool? Deleted)
{
    internal bool IsHeld(Product product) =>
        IsHeld(
            product.AccountingName,
            product.Unit,
            product.SuspendedBySource,
            product.Barcodes.Select(b => b.Value));

    /// <summary>The same of a row read before any transaction; a withdrawn product takes nothing but a deletion.
    /// </summary>
    internal bool IsHeld(ImportState state) =>
        Deleted == true
            ? state.Withdrawn || state.SuspendedBySource
            : !state.Withdrawn && IsHeld(state.AccountingName, state.Unit, state.SuspendedBySource, state.Barcodes);

    private bool IsHeld(string? accountingName, string unit, bool suspendedBySource, IEnumerable<string> barcodes) =>
        AccountingName == accountingName &&
        Unit == unit &&
        ForSale == !suspendedBySource &&
        (Barcodes ?? []).ToHashSet(StringComparer.Ordinal).SetEquals(barcodes);
}

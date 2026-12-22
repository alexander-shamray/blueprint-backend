using Catalog.Application.Products.Imports;
using Catalog.Domain.Common;

namespace Catalog.Application.Products.ImportPrices;

/// <summary>A product's one price, as the system that owns it states it.</summary>
/// <param name="Amount">Nullable, so an omitted amount is a 400 rather than a free product.</param>
public sealed record PriceRecord(string ExternalId, decimal? Amount, string Currency)
{
    /// <summary>Whether a row read before any transaction has the price; a withdrawn product takes none.</summary>
    internal bool IsHeld(ImportState state) =>
        !state.Withdrawn &&
        state is { Amount: { } amount, Currency: { } currency } &&
        PriceRules.IsCurrency(Currency) &&
        PriceRules.IsAmount(Amount!.Value, Currency) &&
        Money.Of(Amount.Value, Currency) == Money.Of(amount, currency);
}

// Removed with: Catalog
using System.Globalization;
using Catalog.Pricing.V1;
using Common.Domain;

namespace Web.Bff.Assistant;

/// <summary>A product as the assistant's tools answer it: its price, and the unit and step it is sold in.</summary>
public sealed record PricedProduct(Guid ProductId, string Name, Price Price, string Unit, decimal QuantityStep)
{
    /// <summary>One entry of Catalog's reply, or null where it breaks <c>pricing.proto</c> (§9.7's rule 6).</summary>
    internal static PricedProduct? Of(ProductPrice price, string currency)
    {
        // Absent is a Catalog older than the fields, whose every product is a piece (pricing.proto).
        decimal step = 1m;

        if (!Guid.TryParse(price.ProductId, out Guid product) ||
            !string.Equals(price.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
            !TryAmount(price.Amount, out decimal amount) || amount < 0 ||
            (price.HasQuantityStep && (!TryAmount(price.QuantityStep, out step) || step <= 0)))
        {
            return null;
        }

        string unit = price.HasUnit ? price.Unit : UnitsOfMeasure.Piece;

        return new PricedProduct(product, price.Name, new Price(amount, price.Currency), unit, step);
    }

    private static bool TryAmount(string text, out decimal amount) =>
        decimal.TryParse(
            text,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out amount);
}

/// <summary>The price of one <see cref="PricedProduct.Unit"/>.</summary>
public sealed record Price(decimal Amount, string Currency);

using Ordering.Domain.Common;

namespace Ordering.Application.Orders;

/// <summary>What a jurisdiction varies in this service: ADR-053's one options class (ADR-337).</summary>
public sealed class OrderingJurisdictionOptions
{
    public const string SectionName = "Ordering:Jurisdiction";

    public TaxOptions Tax { get; set; } = new();
}

/// <summary>The deployment's table of tax rates; empty, every line bears none.</summary>
public sealed class TaxOptions
{
    /// <summary>Whether a product's price already has its tax in it, or the tax is added to it.</summary>
    /// <remarks>Where false, the BFF's quote is short of the order by the tax (ADR-337).</remarks>
    public bool PricesIncludeTax { get; set; } = true;

    /// <summary>What a product with no category, or one the table lacks, is taxed as.</summary>
    public string? DefaultCategory { get; set; }

    /// <summary>Each category's rate, from zero to one.</summary>
    public Dictionary<string, decimal> Rates { get; init; } = [];

    /// <summary>Never a refusal, since a published product must not make an order unplaceable.</summary>
    public TaxRate RateFor(string? category)
    {
        string? known = category is not null && Rates.ContainsKey(category) ? category : DefaultCategory;

        return known is null ? TaxRate.None : TaxRate.Of(known, Rates[known]);
    }
}

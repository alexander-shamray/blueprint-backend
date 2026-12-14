namespace Ordering.Application.Orders.Pricing;

/// <summary>What the built-in pricing rule charges; empty, nothing beside the goods (ADR-345).</summary>
public sealed class PricingOptions
{
    public const string SectionName = "Ordering:Pricing";

    public DeliveryPricingOptions Delivery { get; set; } = new();

    /// <summary>What a tip is taxed as; null for the tax table's default, as a product's is (ADR-339).</summary>
    public string? TipTaxCategory { get; set; }
}

public sealed class DeliveryPricingOptions
{
    /// <summary>What delivery is taxed as; null for the tax table's default.</summary>
    public string? TaxCategory { get; set; }

    /// <summary>Each currency's charge. Once one is stated, an order in a currency that is not here is refused.
    /// </summary>
    public Dictionary<string, DeliveryCharge> Charges { get; init; } = [];
}

public sealed class DeliveryCharge
{
    /// <summary>Required, and zero for a currency delivered to for nothing.</summary>
    public decimal? Amount { get; set; }

    /// <summary>Goods that come to more than this are delivered for nothing; null waives it for none.</summary>
    public decimal? WaivedAbove { get; set; }
}

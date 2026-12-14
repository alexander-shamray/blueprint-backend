using Common.Contracts.Catalog.V1;
using static Platform.IntegrationTests.Contracts.SampleValues;

namespace Platform.IntegrationTests.Contracts.Catalog;

/// <summary>Catalog's samples, which publish events and accept no command.</summary>
internal sealed class CatalogContracts : ContractContext
{
    public override string Service => "Catalog";

    public override IReadOnlyDictionary<Type, Func<object>> Samples { get; } = new Dictionary<Type, Func<object>>
    {
        [typeof(ProductPublished)] = () => new ProductPublished
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            ProductId = Product,
            Name = "Espresso machine",
            ThumbnailUrl = "https://cdn.example.test/espresso.png",
            Amount = 499.99m,
            Currency = "EUR",
            Unit = "KGM",
            QuantityStep = 0.25m,
            QuantityTolerance = 0.1m,
            ExternalId = "000-1742",
            Barcodes = ["4006381333931"],
            Names = new Dictionary<string, string> { ["de-DE"] = "Espressomaschine" },
            TaxCategory = "standard"
        },
        [typeof(PriceChanged)] = () => new PriceChanged
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            ProductId = Product,
            Amount = 449.50m,
            Currency = "EUR"
        },
        [typeof(ProductDiscontinued)] = () => new ProductDiscontinued
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            ProductId = Product
        },
        [typeof(ProductIdentifiersChanged)] = () => new ProductIdentifiersChanged
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            ProductId = Product,
            ExternalId = "000-1742",
            Barcodes = ["4006381333931"]
        },
        [typeof(ProductSuspended)] = () => new ProductSuspended
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            ProductId = Product
        },
        [typeof(ProductResumed)] = () => new ProductResumed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            ProductId = Product
        },
        [typeof(ProductRenamed)] = () => new ProductRenamed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            ProductId = Product,
            Name = "Espresso machine",
            Names = new Dictionary<string, string> { ["de-DE"] = "Espressomaschine" }
        }
    };

    public override string[] AdditiveMembers =>
    [
        // Absent means published before the fields existed, when every product was a piece (ADR-268).
        "Common.Contracts.Catalog.V1.ProductPublished.Unit",
        "Common.Contracts.Catalog.V1.ProductPublished.QuantityStep",
        "Common.Contracts.Catalog.V1.ProductPublished.QuantityTolerance",
        // Absent means not bound, and published before a product had barcodes (ADR-283).
        "Common.Contracts.Catalog.V1.ProductPublished.ExternalId",
        "Common.Contracts.Catalog.V1.ProductPublished.Barcodes",
        // Absent means published before a product had a name per locale (ADR-284).
        "Common.Contracts.Catalog.V1.ProductPublished.Names",
        // Absent means no category, so a deployment's table prices it at its default (ADR-337).
        "Common.Contracts.Catalog.V1.ProductPublished.TaxCategory"
    ];
}

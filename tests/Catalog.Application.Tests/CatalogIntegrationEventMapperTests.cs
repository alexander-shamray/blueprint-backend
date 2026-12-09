using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Common.Application;
using Common.Contracts.Catalog.V1;
using Common.Domain;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>§9.3's allow-list, resolved through <c>AddCatalogApplication</c> as the host resolves it.</summary>
public class CatalogIntegrationEventMapperTests
{
    private static readonly DateTimeOffset Raised = new(2026, 8, 11, 2, 26, 0, TimeSpan.Zero);

    private static IIntegrationEventMapper Mapper()
    {
        ServiceCollection services = new();
        services.AddCatalogApplication();

        return services
            .BuildServiceProvider()
            .CreateScope()
            .ServiceProvider
            .GetRequiredService<IIntegrationEventMapper>();
    }

    [Fact]
    public void The_registered_domain_event_becomes_its_contract()
    {
        var productId = ProductId.New();

        IReadOnlyList<object> mapped = Mapper().Map(
            [
                new ProductPublishedDomainEvent(
                    productId,
                    "Walnut desk",
                    "https://cdn.example/d.jpg",
                    Money.Of(19.99m, "eur"),
                    "KGM",
                    0.25m,
                    0.1m,
                    ["4006381333931"],
                    new Dictionary<string, string> { ["de-DE"] = "Schreibtisch aus Nussbaum" },
                    Raised)
            ]);

        ProductPublished contract = mapped.ShouldHaveSingleItem().ShouldBeOfType<ProductPublished>();

        contract.ProductId.ShouldBe(productId.Value);
        contract.Name.ShouldBe("Walnut desk");
        contract.ThumbnailUrl.ShouldBe("https://cdn.example/d.jpg");
        contract.OccurredAt.ShouldBe(Raised);

        // Money decomposed, since a contract may not carry a domain type (§9.1).
        contract.Amount.ShouldBe(19.99m);
        contract.Currency.ShouldBe("EUR");

        contract.Unit.ShouldBe("KGM");
        contract.QuantityStep.ShouldBe(0.25m);
        contract.QuantityTolerance.ShouldBe(0.1m);
        contract.Barcodes.ShouldBe(["4006381333931"]);
        contract.ExternalId.ShouldBeNull("a product created in one step is not bound (ADR-283)");
        contract.Names.ShouldBe(new Dictionary<string, string> { ["de-DE"] = "Schreibtisch aus Nussbaum" });
    }

    [Fact]
    public void The_correlation_is_the_product_and_the_message_id_is_minted()
    {
        var productId = ProductId.New();

        ProductPublished contract = Mapper()
            .Map(
                [
                    new ProductPublishedDomainEvent(
                        productId,
                        "Desk",
                        null,
                        Money.Of(1m, "EUR"),
                        "C62",
                        1m,
                        0m,
                        [],
                        new Dictionary<string, string>(),
                        Raised)
                ])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<ProductPublished>();

        // A business correlation from the aggregate, not an ambient request id (§9.3).
        contract.CorrelationId.ShouldBe(productId.Value);
        contract.MessageId.ShouldNotBe(Guid.Empty);
        contract.MessageId.ShouldNotBe(contract.CorrelationId);
    }

    [Fact]
    public void A_price_change_becomes_its_contract_correlated_by_the_product()
    {
        var productId = ProductId.New();

        PriceChanged contract = Mapper()
            .Map([new PriceChangedDomainEvent(productId, Money.Of(24.5m, "eur"), Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PriceChanged>();

        contract.ProductId.ShouldBe(productId.Value);
        contract.CorrelationId.ShouldBe(productId.Value);
        contract.MessageId.ShouldNotBe(Guid.Empty);
        contract.OccurredAt.ShouldBe(Raised);
        contract.Amount.ShouldBe(24.5m);
        contract.Currency.ShouldBe("EUR");
    }

    [Fact]
    public void A_withdrawal_becomes_ProductDiscontinued_correlated_by_the_product()
    {
        var productId = ProductId.New();

        ProductDiscontinued contract = Mapper()
            .Map([new ProductDiscontinuedDomainEvent(productId, Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<ProductDiscontinued>();

        contract.ProductId.ShouldBe(productId.Value);
        contract.CorrelationId.ShouldBe(productId.Value);
        contract.MessageId.ShouldNotBe(Guid.Empty);
        contract.OccurredAt.ShouldBe(Raised);
    }

    [Fact]
    public void Changed_identifiers_become_their_contract_correlated_by_the_product()
    {
        var productId = ProductId.New();

        ProductIdentifiersChanged contract = Mapper()
            .Map([new ProductIdentifiersChangedDomainEvent(productId, "000-1742", ["1", "2"], Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<ProductIdentifiersChanged>();

        contract.ProductId.ShouldBe(productId.Value);
        contract.CorrelationId.ShouldBe(productId.Value);
        contract.MessageId.ShouldNotBe(Guid.Empty);
        contract.OccurredAt.ShouldBe(Raised);
        contract.ExternalId.ShouldBe("000-1742");
        contract.Barcodes.ShouldBe(["1", "2"]);
    }

    [Fact]
    public void An_unregistered_domain_event_is_skipped_and_is_not_an_error()
    {
        // §9.3's first row: absence from the registry keeps a domain event off the bus, and is not an error.
        Mapper().Map([new NotPublished(Raised)]).ShouldBeEmpty();
    }

    private sealed record NotPublished(DateTimeOffset OccurredAt) : IDomainEvent;
}

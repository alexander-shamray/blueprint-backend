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
                    "reduced",
                    "erp-1",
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
        contract.TaxCategory.ShouldBe("reduced");
        contract.Barcodes.ShouldBe(["4006381333931"]);
        contract.ExternalId.ShouldBe("erp-1", "a bound draft's publication carries its identifier (ADR-293)");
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
                        null,
                        null,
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
    public void A_suspension_and_a_resumption_become_their_contracts_correlated_by_the_product()
    {
        var productId = ProductId.New();

        IReadOnlyList<object> mapped = Mapper().Map(
            [new ProductSuspendedDomainEvent(productId, Raised), new ProductResumedDomainEvent(productId, Raised)]);

        mapped.Count.ShouldBe(2);
        ProductSuspended suspended = mapped[0].ShouldBeOfType<ProductSuspended>();
        suspended.ProductId.ShouldBe(productId.Value);
        suspended.CorrelationId.ShouldBe(productId.Value);
        suspended.MessageId.ShouldNotBe(Guid.Empty);
        suspended.OccurredAt.ShouldBe(Raised);
        ProductResumed resumed = mapped[1].ShouldBeOfType<ProductResumed>();
        resumed.ProductId.ShouldBe(productId.Value);
        resumed.CorrelationId.ShouldBe(productId.Value);
        resumed.MessageId.ShouldNotBe(suspended.MessageId);
        resumed.OccurredAt.ShouldBe(Raised);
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
    public void A_renaming_becomes_its_contract_with_the_names_whole_and_the_text_change_stays_local()
    {
        var productId = ProductId.New();

        ProductRenamed contract = Mapper()
            .Map(
            [
                new ProductRenamedDomainEvent(
                    productId,
                    "Walnut desk",
                    new Dictionary<string, string> { ["de-DE"] = "Schreibtisch" },
                    Raised),
                new ProductTextChangedDomainEvent(productId, Raised)
            ])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<ProductRenamed>();

        contract.ProductId.ShouldBe(productId.Value);
        contract.CorrelationId.ShouldBe(productId.Value);
        contract.MessageId.ShouldNotBe(Guid.Empty);
        contract.OccurredAt.ShouldBe(Raised);
        contract.Name.ShouldBe("Walnut desk");
        contract.Names.ShouldBe(new Dictionary<string, string> { ["de-DE"] = "Schreibtisch" });
    }

    [Fact]
    public void An_unregistered_domain_event_is_skipped_and_is_not_an_error()
    {
        // §9.3's first row: absence from the registry keeps a domain event off the bus, and is not an error.
        Mapper().Map([new NotPublished(Raised)]).ShouldBeEmpty();
    }

    private sealed record NotPublished(DateTimeOffset OccurredAt) : IDomainEvent;
}

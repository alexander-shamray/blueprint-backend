using Catalog.Application.Products;
using Catalog.Application.Products.GetProduct;
using Catalog.Domain.Categories;
using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Catalog.Infrastructure.Persistence;
using Catalog.TestSupport;
using Common.Application;
using Common.Contracts.Inventory.V2;
using Common.Domain;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>§6.5's one-product read: the row and its text by id, else <see cref="ProductErrors.NotFound"/>.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class GetProductHandlerTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<Guid> SeedAsync(
        string name,
        IReadOnlyCollection<ProductLocalisation>? localisations = null,
        NetContent? netContent = null,
        string unit = UnitsOfMeasure.Piece,
        decimal step = Product.DefaultQuantityStep)
    {
        Product product = Product.Publish(
            name,
            null,
            Money.Of(10m, "EUR"),
            DateTimeOffset.UtcNow,
            unit: unit,
            quantityStep: step,
            description: localisations is null ? null : "Solid walnut.\nOiled.",
            localisations: localisations);
        if (netContent is not null)
            product.SetAttributes("Hollow Oak", "Walnut.\nBrass.", netContent, 365, DateTimeOffset.UtcNow);

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        CatalogDbContext db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        db.Add(product);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return product.Id.Value;
    }

    private async Task<Result<ProductPageDto>> QueryAsync(Guid productId)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IDispatcher dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();

        return await dispatcher.QueryAsync(new GetProductQuery(productId), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_reported_product_carries_its_level_and_an_unreported_one_null()
    {
        Guid reported = await SeedAsync("Reported");
        Guid unreported = await SeedAsync("Unreported");
        await fixture.ExecuteAsync(
            "INSERT INTO catalog.StockLevels (ProductId, QuantityAvailable, AsOf) VALUES ({0}, 4, SYSDATETIMEOFFSET())",
            reported);

        Result<ProductPageDto> withLevel = await QueryAsync(reported);
        Result<ProductPageDto> withoutLevel = await QueryAsync(unreported);

        withLevel.Value.Name.ShouldBe("Reported");
        withLevel.Value.QuantityAvailable.ShouldBe(4);
        withoutLevel.Value.QuantityAvailable.ShouldBeNull("unknown and none are different facts to a screen");
    }

    private async Task HandleAsync<TEvent>(TEvent domainEvent)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IProjectionHandler<TEvent> handler = scope.ServiceProvider.GetRequiredService<IProjectionHandler<TEvent>>();

        await handler.HandleAsync(domainEvent, TestContext.Current.CancellationToken);
    }

    private Task SetPriceAsync(Guid productId, decimal amount) =>
        fixture.ExecuteAsync("UPDATE catalog.Products SET PriceAmount = {0} WHERE Id = {1}", amount, productId);

    [Fact]
    public async Task A_second_read_is_served_from_the_cache_though_the_row_has_changed()
    {
        Guid id = await SeedAsync("Cached");
        (await QueryAsync(id)).Value.Amount.ShouldBe(10m);

        await SetPriceAsync(id, 99m);

        (await QueryAsync(id)).Value.Amount.ShouldBe(10m, "nothing has invalidated the key yet (§8.2)");
    }

    [Fact]
    public async Task A_price_change_drops_the_cached_row()
    {
        Guid id = await SeedAsync("Repriced");
        await QueryAsync(id);
        await SetPriceAsync(id, 24.5m);

        await HandleAsync(
            new PriceChangedDomainEvent(new ProductId(id), Money.Of(24.5m, "EUR"), DateTimeOffset.UtcNow));

        (await QueryAsync(id)).Value.Amount.ShouldBe(24.5m);
    }

    [Fact]
    public async Task An_attribute_change_drops_the_cached_row()
    {
        Guid id = await SeedAsync("Described");
        (await QueryAsync(id)).Value.Brand.ShouldBeNull();
        await fixture.ExecuteAsync("UPDATE catalog.Products SET Brand = N'Hollow Oak' WHERE Id = {0}", id);

        await HandleAsync(new ProductAttributesChangedDomainEvent(new ProductId(id), DateTimeOffset.UtcNow));

        (await QueryAsync(id)).Value.Brand.ShouldBe("Hollow Oak");
    }

    [Fact]
    public async Task A_new_category_drops_the_cached_row()
    {
        Guid id = await SeedAsync("Placed");
        (await QueryAsync(id)).Value.CategoryId.ShouldBeNull();
        var lamps = Category.Create("Desk lamps", null);
        await fixture.ExecuteAsync(
            "INSERT INTO catalog.Categories (Id, Name, ParentId, Depth) VALUES ({0}, N'Desk lamps', NULL, 0)",
            lamps.Id.Value);
        await fixture.ExecuteAsync("UPDATE catalog.Products SET CategoryId = {0} WHERE Id = {1}", lamps.Id.Value, id);

        await HandleAsync(new ProductCategorisedDomainEvent(new ProductId(id), DateTimeOffset.UtcNow));

        (await QueryAsync(id)).Value.CategoryId.ShouldBe(lamps.Id.Value);
    }

    private Task AddImageAsync(Guid productId, string name, int position) =>
        fixture.ExecuteAsync(
            "INSERT INTO catalog.ProductGalleryImages (ProductId, [Key], Url, Position) VALUES ({0}, {1}, {2}, {3})",
            productId,
            $"products/s/{name}.jpg",
            $"https://images.test/{name}.jpg",
            position);

    [Fact]
    public async Task The_row_carries_the_gallery_in_its_sellers_order_and_a_change_drops_it()
    {
        Guid id = await SeedAsync("Pictured");
        await AddImageAsync(id, "second", 1);
        await AddImageAsync(id, "first", 0);

        (await QueryAsync(id)).Value.Gallery.ShouldBe(
            ["https://images.test/first.jpg", "https://images.test/second.jpg"],
            "the position orders it, not the key or the insert");

        await fixture.ExecuteAsync("DELETE FROM catalog.ProductGalleryImages WHERE ProductId = {0}", id);
        (await QueryAsync(id)).Value.Gallery.Count.ShouldBe(2, "nothing has invalidated the key yet (§8.2)");

        await HandleAsync(new ProductGalleryChangedDomainEvent(new ProductId(id), DateTimeOffset.UtcNow));

        (await QueryAsync(id)).Value.Gallery.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_row_carries_the_attributes_and_a_price_per_kilogram_its_cached_price_gives()
    {
        Guid id = await SeedAsync("Walnut oil", netContent: NetContent.Of(250m, NetContent.Gram));
        Guid byTheKilogram = await SeedAsync("Walnuts", unit: "KGM", step: 0.25m);
        Guid plain = await SeedAsync("Plain");

        ProductPageDto product = (await QueryAsync(id)).Value;

        product.Unit.ShouldBe(UnitsOfMeasure.Piece);
        product.QuantityStep.ShouldBe(Product.DefaultQuantityStep);
        product.Brand.ShouldBe("Hollow Oak");
        product.Composition.ShouldBe("Walnut.\nBrass.");
        product.NetContentAmount.ShouldBe(250m);
        product.NetContentUnit.ShouldBe(NetContent.Gram);
        product.ShelfLifeDays.ShouldBe(365);
        product.PricePerKilogramOrLitre.ShouldBe(new PricePerMeasureDto(40m, "EUR", NetContent.Kilogram));
        (await QueryAsync(byTheKilogram)).Value.QuantityStep.ShouldBe(0.25m);
        (await QueryAsync(byTheKilogram))
            .Value.PricePerKilogramOrLitre.ShouldBe(new PricePerMeasureDto(10m, "EUR", NetContent.Kilogram));
        (await QueryAsync(plain))
            .Value.PricePerKilogramOrLitre.ShouldBeNull("a piece that holds no stated mass has no price per kilogram");

        await SetPriceAsync(id, 99m);
        ProductPageDto cached = (await QueryAsync(id)).Value;
        cached.PricePerKilogramOrLitre.ShouldBe(
            new PricePerMeasureDto(cached.Amount * 4, "EUR", NetContent.Kilogram),
            "the figure is the served price's, never a second one (ADR-295)");
    }

    [Fact]
    public async Task A_withdrawal_drops_the_cached_row_so_the_read_is_the_not_found_error()
    {
        Guid id = await SeedAsync("Withdrawn");
        await QueryAsync(id);
        await fixture.ExecuteAsync("UPDATE catalog.Products SET WithdrawnAt = SYSDATETIMEOFFSET() WHERE Id = {0}", id);

        await HandleAsync(new ProductDiscontinuedDomainEvent(new ProductId(id), DateTimeOffset.UtcNow));

        (await QueryAsync(id)).Error.ShouldBe(ProductErrors.NotFound);
    }

    [Fact]
    public async Task A_stock_level_drops_the_cached_row_after_it_is_written()
    {
        Guid id = await SeedAsync("Restocked");
        (await QueryAsync(id)).Value.QuantityAvailable.ShouldBeNull();

        await using (AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<StockLevelChanged>>().HandleAsync(
                new StockLevelChanged
                {
                    MessageId = Guid.CreateVersion7(),
                    CorrelationId = id,
                    OccurredAt = DateTimeOffset.UtcNow,
                    ProductId = id,
                    QuantityAvailable = 7
                },
                TestContext.Current.CancellationToken);
        }

        (await QueryAsync(id)).Value.QuantityAvailable.ShouldBe(7);
    }

    [Fact]
    public async Task A_miss_is_not_kept_so_the_row_that_appears_later_is_read()
    {
        Guid id = await SeedAsync("Soon");
        await fixture.ExecuteAsync("UPDATE catalog.Products SET WithdrawnAt = SYSDATETIMEOFFSET() WHERE Id = {0}", id);
        (await QueryAsync(id)).IsFailure.ShouldBeTrue();

        await fixture.ExecuteAsync("UPDATE catalog.Products SET WithdrawnAt = NULL WHERE Id = {0}", id);

        (await QueryAsync(id)).IsSuccess.ShouldBeTrue("a cached miss would hide a row no event removes");
    }

    [Fact]
    public async Task Each_own_event_has_a_projection_so_the_dispatcher_stages_its_local_row()
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IProjectionRegistry registry = scope.ServiceProvider.GetRequiredService<IProjectionRegistry>();
        var product = new ProductId(Guid.CreateVersion7());

        registry
            .HasHandler(new PriceChangedDomainEvent(product, Money.Of(1m, "EUR"), DateTimeOffset.UtcNow))
            .ShouldBeTrue();
        registry.HasHandler(new ProductDiscontinuedDomainEvent(product, DateTimeOffset.UtcNow)).ShouldBeTrue();
        registry.HasHandler(new ProductAttributesChangedDomainEvent(product, DateTimeOffset.UtcNow)).ShouldBeTrue();
        registry.HasHandler(new ProductCategorisedDomainEvent(product, DateTimeOffset.UtcNow)).ShouldBeTrue();
        registry.HasHandler(new ProductGalleryChangedDomainEvent(product, DateTimeOffset.UtcNow)).ShouldBeTrue();
    }

    [Fact]
    public async Task The_row_carries_the_description_and_each_localisation_in_locale_order()
    {
        Guid id = await SeedAsync(
            "Walnut desk",
            [
                new ProductLocalisation("fr-FR", "Bureau en noyer", null),
                new ProductLocalisation("de-DE", "Schreibtisch aus Nussbaum", "Massiv.")
            ]);
        Guid plain = await SeedAsync("Plain");

        ProductPageDto product = (await QueryAsync(id)).Value;

        product.Description.ShouldBe("Solid walnut.\nOiled.");
        product.Localisations.ShouldBe(
        [
            new ProductLocalisationDto("de-DE", "Schreibtisch aus Nussbaum", "Massiv."),
            new ProductLocalisationDto("fr-FR", "Bureau en noyer", null)
        ]);
        (await QueryAsync(plain)).Value.Localisations.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_unknown_id_is_the_not_found_error()
    {
        await SeedAsync("Present");

        Result<ProductPageDto> result = await QueryAsync(Guid.CreateVersion7());

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(ProductErrors.NotFound);
    }
}

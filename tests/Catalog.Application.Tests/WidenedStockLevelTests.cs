using Catalog.Application.Products.GetOwnProducts;
using Catalog.Application.Products.GetProduct;
using Catalog.Application.Products.GetProducts;
using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Catalog.Infrastructure.Persistence;
using Catalog.TestSupport;
using Common.Application;
using Common.Contracts.Inventory.V1;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>§7.4: the next release widens the level under this one, whose reads and write go on (ADR-281).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class WidenedStockLevelTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Seller = Guid.CreateVersion7();

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await fixture.ExecuteAsync(
            "ALTER TABLE catalog.StockLevels ALTER COLUMN QuantityAvailable decimal(19,3) NOT NULL;");
    }

    public async ValueTask DisposeAsync() =>
        await fixture.ExecuteAsync("ALTER TABLE catalog.StockLevels ALTER COLUMN QuantityAvailable int NOT NULL;");

    [Fact]
    public async Task A_level_is_written_and_every_read_of_it_still_answers()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Product product = Product.Publish(
            "Widened",
            null,
            Money.Of(10m, "EUR"),
            DateTimeOffset.UtcNow,
            new SellerId(Seller));
        CatalogDbContext db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        db.Add(product);
        await db.SaveChangesAsync(ct);

        await scope.ServiceProvider
            .GetRequiredService<IIntegrationEventHandler<StockLevelChanged>>()
            .HandleAsync(
                new StockLevelChanged
                {
                    MessageId = Guid.CreateVersion7(),
                    CorrelationId = product.Id.Value,
                    OccurredAt = DateTimeOffset.UtcNow,
                    ProductId = product.Id.Value,
                    QuantityAvailable = 4
                },
                ct);

        IDispatcher dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();
        (await dispatcher.QueryAsync(new GetProductQuery(product.Id.Value), ct)).Value.QuantityAvailable.ShouldBe(4);
        (await dispatcher.QueryAsync(new GetProductsQuery(null, 10), ct))
            .Items.ShouldHaveSingleItem().QuantityAvailable.ShouldBe(4);

        GetOwnProductsHandler own =
            new(scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>(), new SellerUser());
        (await own.HandleAsync(new GetOwnProductsQuery(null, 10), ct))
            .Items.ShouldHaveSingleItem().QuantityAvailable.ShouldBe(4);
    }

    /// <summary>The seller as the caller, since a scope with no request has no principal.</summary>
    private sealed class SellerUser : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public Guid Id => Seller;

        public bool TryGetId(out Guid id)
        {
            id = Seller;
            return true;
        }

        public bool HasPermission(string permission) => false;
    }
}

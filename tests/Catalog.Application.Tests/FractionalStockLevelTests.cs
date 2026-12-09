using Catalog.Application.Products.GetOwnProducts;
using Catalog.Application.Products.GetProduct;
using Catalog.Application.Products.GetProducts;
using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Catalog.Infrastructure.Persistence;
using Catalog.TestSupport;
using Common.Application;
using Common.Contracts.Inventory.V2;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>A version 2 level with a fraction, written and read back by every read of it as it was (ADR-282).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class FractionalStockLevelTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Seller = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_fractional_level_is_written_and_every_read_of_it_answers_it()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Product product = Product.Publish(
            "Weighed",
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
                    QuantityAvailable = 4.25m
                },
                ct);

        IDispatcher dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();
        (await dispatcher.QueryAsync(new GetProductQuery(product.Id.Value), ct))
            .Value.QuantityAvailable.ShouldBe(4.25m);
        (await dispatcher.QueryAsync(new GetProductsQuery(null, 10), ct))
            .Items.ShouldHaveSingleItem().QuantityAvailable.ShouldBe(4.25m);

        GetOwnProductsHandler own =
            new(scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>(), new SellerUser());
        (await own.HandleAsync(new GetOwnProductsQuery(null, 10), ct))
            .Items.ShouldHaveSingleItem().QuantityAvailable.ShouldBe(4.25m);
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

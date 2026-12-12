using Common.Domain;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;
using Inventory.Domain.Stock.Events;
using Shouldly;
using Xunit;

namespace Inventory.Domain.Tests;

/// <summary>The aggregate announces what the ledger wrote; the count's rules are StockLedgerTests'.</summary>
public class StockItemTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Announcing_raises_the_level_and_the_instant_the_ledger_stamped()
    {
        ProductId product = ProductId.New();
        StockItem item = StockItem.Rehydrate(product, available: 3, updatedAt: Now);

        LocationId location = LocationId.New();

        item.Announce(new ReservedLevel(product, 7, location, 3, Now.AddTicks(5)));

        StockLevelChangedDomainEvent raised = item.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<StockLevelChangedDomainEvent>();
        raised.ProductId.ShouldBe(product);
        raised.Available.ShouldBe(7);
        raised.LocationId.ShouldBe(location);
        raised.LocationAvailable.ShouldBe(3);
        raised.OccurredAt.ShouldBe(Now.AddTicks(5), "the stamp orders the product's events, not a clock read here");
    }

    [Fact]
    public void Announcing_another_products_level_is_refused()
    {
        StockItem item = StockItem.Rehydrate(ProductId.New(), available: 0, updatedAt: Now);

        DomainException thrown = Should.Throw<DomainException>(() =>
            item.Announce(new ReservedLevel(ProductId.New(), 1, LocationId.New(), 1, Now)));

        thrown.Message.ShouldBe("A level is announced by its own product's stock.");
        item.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Announcing_a_shortfall_names_the_product_and_the_location()
    {
        ProductId product = ProductId.New();
        LocationId location = LocationId.New();
        StockItem item = StockItem.Rehydrate(product, available: 0, updatedAt: Now);

        item.AnnounceShortfall(location, Now);

        item.DomainEvents.ShouldHaveSingleItem().ShouldBe(new ImportShortfallDomainEvent(product, location, Now));
    }
}

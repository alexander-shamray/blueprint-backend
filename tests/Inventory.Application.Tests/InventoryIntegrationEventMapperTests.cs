using Common.Application;
using Common.Contracts.Inventory.V1;
using Common.Contracts.Inventory.V2;
using Inventory.Application;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Reservations.Events;
using Inventory.Domain.Stock;
using Inventory.Domain.Stock.Events;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Inventory.Application.Tests;

public class InventoryIntegrationEventMapperTests
{
    private static readonly DateTimeOffset Raised = new(2026, 9, 18, 9, 0, 0, TimeSpan.Zero);

    private static IIntegrationEventMapper Mapper()
    {
        ServiceCollection services = new();
        services.AddInventoryApplication();
        return services
            .BuildServiceProvider()
            .CreateScope().ServiceProvider
            .GetRequiredService<IIntegrationEventMapper>();
    }

    [Fact]
    public void A_level_change_becomes_its_version_2_contract_with_the_product_as_correlation()
    {
        ProductId product = ProductId.New();

        LocationId location = LocationId.New();

        IReadOnlyList<object> mapped =
            Mapper().Map([new StockLevelChangedDomainEvent(product, 7.25m, location, 2.5m, Raised)]);

        // Version 2 alone, as no message is published in both (ADR-282).
        StockLevelChanged contract = mapped.ShouldHaveSingleItem().ShouldBeOfType<StockLevelChanged>();
        contract.ProductId.ShouldBe(product.Value);
        contract.QuantityAvailable.ShouldBe(7.25m);
        contract.LocationId.ShouldBe(location.Value);
        contract.LocationAvailable.ShouldBe(2.5m);
        contract.CorrelationId.ShouldBe(product.Value);
        contract.OccurredAt.ShouldBe(Raised);
        contract.MessageId.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public void The_three_reservation_events_become_their_contracts_correlated_on_the_order()
    {
        OrderId order = OrderId.New();
        ProductId short1 = ProductId.New();
        ProductId held = ProductId.New();
        LocationId location = LocationId.New();

        IReadOnlyList<object> mapped = Mapper().Map(
        [
            new StockReservedDomainEvent(order, [new ReservationLine(held, 1.5m, location)], Raised),
            new StockReservationFailedDomainEvent(order, [short1], Raised),
            new StockReleasedDomainEvent(order, Raised)
        ]);

        mapped.Count.ShouldBe(3);
        StockReserved reserved = mapped[0].ShouldBeOfType<StockReserved>();
        reserved.OrderId.ShouldBe(order.Value);
        reserved.Lines
            .ShouldNotBeNull()
            .ShouldBe([new ReservedLine(held.Value, 1.5m, location.Value)], "each line where it is held");
        mapped[1].ShouldBeOfType<StockReservationFailed>().UnavailableProductIds.ShouldBe([short1.Value]);
        mapped[2].ShouldBeOfType<StockReleased>().CorrelationId.ShouldBe(order.Value);
    }

    [Fact]
    public void A_refused_move_becomes_its_contract_with_where_each_line_was_asked_for_and_is_held()
    {
        OrderId order = OrderId.New();
        ProductId product = ProductId.New();
        LocationId asked = LocationId.New();
        LocationId heldAt = LocationId.New();

        IReadOnlyList<object> mapped = Mapper().Map(
            [new StockMoveFailedDomainEvent(order, 3, [new(product, asked, heldAt)], Raised)]);

        StockMoveFailed contract = mapped.ShouldHaveSingleItem().ShouldBeOfType<StockMoveFailed>();
        (contract.OrderId, contract.CorrelationId, contract.Revision).ShouldBe((order.Value, order.Value, 3));
        contract.OccurredAt.ShouldBe(Raised);
        contract.Lines.ShouldBe(
            [new Common.Contracts.Inventory.V1.UnmovedLine(product.Value, asked.Value, heldAt.Value)]);
    }
}

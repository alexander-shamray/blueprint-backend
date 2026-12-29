using Common.Application;
using Common.Infrastructure.Persistence;
using Common.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Orders;
using Ordering.Application.Orders.Packing.GetPackingOrder;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.Pricing;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Carts;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>An order's tax through the handler, the projection and the columns that keep it (ADR-337).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderTaxTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Buyer = new("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TaxOptions Table(bool pricesIncludeTax) => new()
    {
        PricesIncludeTax = pricesIncludeTax,
        DefaultCategory = "ordinary",
        Rates = { ["ordinary"] = 0.2m, ["moon-cheese"] = 0.0725m }
    };

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData(false, 26.25, 2.25)]
    [InlineData(true, 24.00, 2.02)]
    public async Task A_placed_order_keeps_each_lines_rate_amount_and_name_and_reads_back_at_the_same_total(
        bool pricesIncludeTax,
        double total,
        double tax)
    {
        Guid cheese = await ProductAsync(10m, "Moon cheese", "moon-cheese");
        Guid lamp = await ProductAsync(2m, name: null, category: "unheard-of");

        Order order = await ReadAsync(await PlaceAsync(Table(pricesIncludeTax), (cheese, 2m), (lamp, 2m)));

        order.PricesIncludeTax.ShouldBe(pricesIncludeTax);
        order.Total.ShouldBe(Money.Of((decimal)total, "EUR"));
        order.TaxTotal.ShouldBe(Money.Of((decimal)tax, "EUR"));
        order.AuthorisationAmount.ShouldBe(order.Total);

        OrderLine cheeses = order.Lines.Single(l => l.ProductId.Value == cheese);
        cheeses.ProductName.ShouldBe("Moon cheese");
        cheeses.Tax.ShouldBe(TaxRate.Of("moon-cheese", 0.0725m));
        OrderLine lamps = order.Lines.Single(l => l.ProductId.Value == lamp);
        lamps.ProductName.ShouldBeNull("no event named it here");
        lamps.Tax.ShouldBe(TaxRate.Of("ordinary", 0.2m), "the table does not have the product's category");
    }

    [Fact]
    public async Task The_packer_is_shown_the_total_with_the_tax_on_top_and_an_accepted_proposal_keeps_its_rate()
    {
        Guid cheese = await ProductAsync(10m, "Moon cheese", "moon-cheese");
        Guid id = await PlaceAsync(Table(pricesIncludeTax: false), (cheese, 2m));
        await ChangeAsync(
            id,
            order =>
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                order.ConfirmStock(now);
                order.ConfirmPayment(PaymentReference.Of("pay-1"), now);
                order.Propose(
                    Guid.CreateVersion7(),
                    [],
                    now,
                    TimeSpan.FromMinutes(5),
                    [
                        new OrderAddition(
                            ProductId.New(),
                            "C62",
                            1m,
                            Money.Of(10m, "EUR"),
                            order.Lines[0].Id,
                            "Lamp",
                            TaxRate.Of("ordinary", 0.2m))
                    ]);
            });

        PackingOrder shown = (await PackingAsync(id)).ShouldNotBeNull();
        shown.Total.ShouldBe(21.45m);
        shown.HeldAmount.ShouldBe(21.45m);
        shown.Proposal.ShouldNotBeNull().Total.ShouldBe(12m);

        await ChangeAsync(
            id,
            order => order.AcceptProposal(order.OpenProposal!.Id, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5)));

        Order accepted = await ReadAsync(id);
        OrderLine lamp = accepted.Lines.Single(l => l.Quantity > 0);
        lamp.Tax.ShouldBe(TaxRate.Of("ordinary", 0.2m));
        lamp.ProductName.ShouldBe("Lamp");
        accepted.Total.ShouldBe(Money.Of(12m, "EUR"));
        (await PackingAsync(id)).ShouldNotBeNull().Total.ShouldBe(12m);
    }

    [Fact]
    public async Task The_migration_names_the_lines_still_to_be_packed_and_taxes_no_order_placed_before_it()
    {
        // A database of its own, so no suite sees the schema half migrated.
        await using OrderingDbContext db = new(
            new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(
                    new SqlConnectionStringBuilder(fixture.ConnectionString)
                    {
                        InitialCatalog = "OrderTaxMigration_" + Guid.NewGuid().ToString("N")
                    }.ConnectionString)
                .Options);
        await db.GetService<IMigrator>().MigrateAsync("AddOrderAmendmentProposals", Ct);
        Guid product = Guid.CreateVersion7();
        Guid open = Guid.CreateVersion7();
        Guid shipped = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO ordering.Products (ProductId, Name, NamedAt)
            VALUES ({product}, N'Lamp', SYSDATETIMEOFFSET());
            INSERT INTO ordering.Orders
                (Id, CustomerId, Status, Currency, PlacedAt,
                 ShipToLine1, ShipToCity, ShipToPostalCode, ShipToCountry)
            VALUES
                ({open}, {Buyer}, N'Confirmed', N'EUR', SYSDATETIMEOFFSET(), N'1 Test Street', N'Almaty', N'1', N'KZ'),
                ({shipped}, {Buyer}, N'Shipped', N'EUR', SYSDATETIMEOFFSET(), N'1 Test Street', N'Almaty', N'1', N'KZ');
            INSERT INTO ordering.OrderLines (Id, OrderId, ProductId, Quantity, UnitPriceAmount, UnitPriceCurrency)
            VALUES
                (NEWID(), {open}, {product}, 2, 5, N'EUR'),
                (NEWID(), {shipped}, {product}, 2, 5, N'EUR');
            """,
            Ct);

        await db.Database.MigrateAsync(Ct);

        Order before = (await new OrderRepository(db).GetAsync(new OrderId(open), Ct)).ShouldNotBeNull();
        before.PricesIncludeTax.ShouldBeTrue();
        before.Total.ShouldBe(Money.Of(10m, "EUR"));
        before.TaxTotal.ShouldBe(Money.Zero("EUR"));
        before.Lines.Single().Tax.ShouldBe(TaxRate.None);
        before.Lines.Single().ProductName.ShouldBe("Lamp");
        (await new OrderRepository(db).GetAsync(new OrderId(shipped), Ct)).ShouldNotBeNull()
            .Lines.Single().ProductName.ShouldBeNull("no event carries its lines again");
    }

    private async Task<Guid> PlaceAsync(TaxOptions tax, params (Guid Product, decimal Quantity)[] items)
    {
        await using OrderingDbContext db = Context();
        // The customer's lock is the transaction's (ADR-137).
        await using IDbContextTransaction unit = await db.Database.BeginTransactionAsync(Ct);
        PlaceOrderCommand command = new(
            Guid.CreateVersion7(),
            [.. items.Select(i => new PlaceOrderItem(i.Product, i.Quantity))],
            new AddressDto("1 Test Street", null, "Almaty", "050000", "KZ"),
            "EUR");
        PricedOrderContext pricing = new();
        BuiltInPricing step = new(new PricingOptions());
        PlaceOrderHandler handler = new(
            new OrderRepository(db),
            pricing,
            step,
            new PersonalDataErasureRepository(db, new Caller(), new CustomerLockQueue()),
            new CartRepository(db),
            new Caller(),
            fixture.Factory.Services.GetRequiredService<IPriceHoldRules>(),
            TimeProvider.System);
        OrderPricer pricer = new(
            new ProjectedPriceReader(fixture.Factory.Services.GetRequiredService<IDbConnectionFactory>()),
            step,
            new Caller(),
            tax,
            new PricingOptions());
        Result<Guid> placed = await new PlaceOrderPricing(
                pricer,
                step,
                pricing,
                new NoMarkers(),
                new IdempotencyContext())
            .HandleAsync(command, () => handler.HandleAsync(command, Ct), Ct);
        await db.SaveChangesAsync(Ct);
        await unit.CommitAsync(Ct);
        return placed.Value;
    }

    private async Task ChangeAsync(Guid id, Action<Order> change)
    {
        await using OrderingDbContext db = Context();
        change((await new OrderRepository(db).GetAsync(new OrderId(id), Ct)).ShouldNotBeNull());
        await db.SaveChangesAsync(Ct);
    }

    private async Task<Order> ReadAsync(Guid id)
    {
        await using OrderingDbContext db = Context();
        return (await new OrderRepository(db).GetAsync(new OrderId(id), Ct)).ShouldNotBeNull();
    }

    private Task<PackingOrder?> PackingAsync(Guid id) =>
        new GetPackingOrderHandler(
            fixture.Factory.Services.GetRequiredService<IDbConnectionFactory>(),
            new Caller(),
            TimeProvider.System,
            new OrderFulfilmentOptions()).HandleAsync(new GetPackingOrderQuery(id), Ct);

    private OrderingDbContext Context() =>
        new(new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer(fixture.ConnectionString).Options);

    private async Task<Guid> ProductAsync(decimal amount, string? name, string? category)
    {
        Guid product = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt)
            VALUES ({0}, 'EUR', {1}, 1, SYSDATETIMEOFFSET());
            INSERT INTO ordering.ProductUnits (ProductId, Unit, QuantityStep, QuantityTolerance, TaxCategory)
            VALUES ({0}, 'C62', 1, 0, {2});
            """,
            product,
            amount,
            category!);
        if (name is not null)
        {
            await fixture.ExecuteAsync(
                "INSERT INTO ordering.Products (ProductId, Name, NamedAt) VALUES ({0}, {1}, SYSDATETIMEOFFSET())",
                product,
                name);
        }

        return product;
    }

    private sealed class Caller : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public Guid Id => Buyer;

        public bool TryGetId(out Guid id)
        {
            id = Buyer;
            return true;
        }

        public bool HasPermission(string permission) => true;
    }
}

using Common.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Orders;
using Ordering.Application.Orders.Packing.GetPackingOrder;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>An order's charges and discounts through the columns that keep them and the packer's read (ADR-339).
/// </summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderChargesAndDiscountsTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly ChargeKind Delivery = ChargeKind.Of("delivery");

    private static readonly TaxRate Standard = TaxRate.Of("standard", 0.2m);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task An_order_reads_back_at_the_total_it_was_placed_at_and_the_packer_is_shown_the_same()
    {
        Order placed = AnOrder();
        placed.Total.ShouldBe(Eur(18.73m));
        await SaveAsync(placed);

        Order order = await ReadAsync(placed.Id);

        order.Total.ShouldBe(placed.Total);
        order.AuthorisationAmount.ShouldBe(placed.AuthorisationAmount);
        order.DiscountTotal.ShouldBe(Eur(4.50m));
        OrderLine lamp = order.Lines.Single(l => l.ProductName == "Lamp");
        lamp.DiscountAmount.ShouldBe(Eur(2.06m));
        lamp.Discounts.ShouldBe([new GrantedDiscount("promotion", 1m), new GrantedDiscount("loyalty", 1.06m)]);
        OrderCharge delivery = order.Charges.ShouldHaveSingleItem();
        delivery.Id.ShouldBe(Delivery);
        delivery.Amount.ShouldBe(Eur(3m));
        delivery.Discounts.ShouldBe([new GrantedDiscount("promotion", 1.5m)]);
        delivery.Tax.ShouldBe(Standard);
        delivery.TaxAmount.ShouldBe(Eur(0.30m));

        PackingOrder shown = (await PackingAsync(placed.Id)).ShouldNotBeNull();
        shown.Total.ShouldBe(18.73m);
        shown.HeldAmount.ShouldBe(19.48m);
    }

    [Fact]
    public async Task An_amendment_read_back_from_the_columns_rescales_from_what_was_granted()
    {
        Order placed = AnOrder();
        await SaveAsync(placed);
        OrderLineId apples = placed.Lines.Single(l => l.ProductName == "Apples").Id;

        foreach (decimal quantity in new[] { 0.333m, 2.2m })
        {
            await using OrderingDbContext db = Context();
            Order order = (await new OrderRepository(db).GetAsync(placed.Id, Ct)).ShouldNotBeNull();
            order.Amend(Guid.CreateVersion7(), [(apples, quantity)], DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(Ct);
        }

        Order amended = await ReadAsync(placed.Id);
        amended.Lines.Single(l => l.Id == apples).DiscountAmount.ShouldBe(Eur(1.03m));
        amended.Total.ShouldBe(Eur(19.48m));
        (await PackingAsync(placed.Id)).ShouldNotBeNull().Total.ShouldBe(19.48m);
    }

    [Fact]
    public async Task A_line_the_release_before_inserts_has_no_discount()
    {
        Order placed = AnOrder();
        await SaveAsync(placed);
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.OrderLines (Id, OrderId, ProductId, Quantity, UnitPriceAmount, UnitPriceCurrency)
            VALUES (NEWID(), {0}, NEWID(), 1, 5, N'EUR');
            """,
            placed.Id.Value);

        Order order = await ReadAsync(placed.Id);

        OrderLine older = order.Lines.Single(l => l.UnitPrice == Eur(5m));
        older.Discounts.ShouldBeEmpty();
        older.DiscountAmount.ShouldBe(Eur(0m));
    }

    private static Money Eur(decimal amount) => Money.Of(amount, "EUR");

    /// <summary>Confirmed, so that it may be packed and amended.</summary>
    private static Order AnOrder()
    {
        var lamp = ProductId.New();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [
                new(ProductId.New(), "KGM", 2m, Eur(4m), 0.1m, "Apples", TaxRate.Of("reduced", 0.05m)),
                new(lamp, "C62", 1m, Eur(9.99m), 0m, "Lamp", Standard)
            ],
            "EUR",
            [],
            now,
            pricesIncludeTax: false,
            charges: [new(Delivery, Eur(3m), Standard)],
            discounts:
            [
                new("loyalty", Eur(2m)),
                new("promotion", Eur(1m), lamp),
                new("promotion", Eur(1.5m), Charge: Delivery)
            ]);
        order.ConfirmStock(now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), now);
        return order;
    }

    private async Task SaveAsync(Order order)
    {
        await using OrderingDbContext db = Context();
        new OrderRepository(db).Add(order);
        await db.SaveChangesAsync(Ct);
    }

    private async Task<Order> ReadAsync(OrderId id)
    {
        await using OrderingDbContext db = Context();
        return (await new OrderRepository(db).GetAsync(id, Ct)).ShouldNotBeNull();
    }

    private Task<PackingOrder?> PackingAsync(OrderId id) =>
        new GetPackingOrderHandler(
            fixture.Factory.Services.GetRequiredService<IDbConnectionFactory>(),
            new NobodyInParticular(),
            TimeProvider.System,
            new OrderFulfilmentOptions()).HandleAsync(new GetPackingOrderQuery(id.Value), Ct);

    private OrderingDbContext Context() =>
        new(new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer(fixture.ConnectionString).Options);

    private sealed class NobodyInParticular : ICurrentUser
    {
        public bool IsAuthenticated => false;

        public Guid Id => throw new InvalidOperationException("The packer's read asks for no subject.");

        public bool TryGetId(out Guid id)
        {
            id = default;
            return false;
        }

        public bool HasPermission(string permission) => true;
    }
}

using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Ordering.Application.Carts.AddRunningOut;
using Ordering.Application.Orders;
using Ordering.Application.Privacy;
using Ordering.Application.RegularPurchases;
using Ordering.Domain.Carts;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>What a customer is running out of, put in their cart (ADR-353).</summary>
public class AddRunningOutTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    private static readonly TestUser Customer = new(Guid.CreateVersion7());

    private readonly Carts _carts = new();

    private readonly Profile _profile = new();

    private readonly Dictionary<ProductId, PricedProduct> _prices = [];

    [Fact]
    public async Task Only_what_is_running_out_is_added_at_what_was_bought_last()
    {
        ProductId milk = Regular(boughtDaysAgo: 10, quantity: 2m);
        Regular(boughtDaysAgo: 1, quantity: 2m);
        Regular(boughtDaysAgo: 40, quantity: 2m);

        RunningOutAdded added = await AddAsync();

        added.Added.ShouldBe([milk]);
        added.LeftOut.ShouldBeEmpty();
        _carts.Held.ShouldNotBeNull().Lines.ShouldBe([new CartLine(milk, 2m)]);
    }

    [Fact]
    public async Task A_product_the_cart_holds_keeps_its_quantity_and_a_repeat_changes_nothing()
    {
        ProductId milk = Regular(boughtDaysAgo: 10, quantity: 2m);
        ProductId bread = Regular(boughtDaysAgo: 10, quantity: 1m);
        _carts.Held = Cart.Open(new CustomerId(Customer.Id), "EUR", Now);
        _carts.Held.Set(milk, 5m, "EUR", Now);

        (await AddAsync()).Added.ShouldBe([bread]);
        long version = _carts.Held.Version;
        (await AddAsync()).Added.ShouldBeEmpty();

        _carts.Held.Lines.ShouldBe([new CartLine(milk, 5m), new CartLine(bread, 1m)]);
        _carts.Held.Version.ShouldBe(version);
    }

    [Theory]
    [InlineData(1.02, 0.1, 1.0)]
    [InlineData(0.02, 0.1, 0.1)]
    [InlineData(1500, 1, 999)]
    [InlineData(1500, 2, 998)]
    public async Task The_quantity_is_the_nearest_one_an_order_takes(double bought, double step, double added)
    {
        Regular(boughtDaysAgo: 10, quantity: (decimal)bought, step: (decimal)step);

        await AddAsync();

        _carts.Held.ShouldNotBeNull().Lines.ShouldHaveSingleItem().Quantity.ShouldBe((decimal)added);
    }

    [Fact]
    public async Task What_is_not_sold_in_the_currency_is_named_and_makes_no_cart()
    {
        ProductId gone = Regular(boughtDaysAgo: 10, quantity: 2m);
        _prices.Remove(gone);

        RunningOutAdded added = await AddAsync();

        added.Added.ShouldBeEmpty();
        added.LeftOut.ShouldBe([gone]);
        _carts.Held.ShouldBeNull();
    }

    [Fact]
    public async Task What_a_full_cart_has_no_room_for_is_named()
    {
        ProductId milk = Regular(boughtDaysAgo: 10, quantity: 2m);
        ProductId bread = Regular(boughtDaysAgo: 10, quantity: 2m);
        _carts.Held = Cart.Open(new CustomerId(Customer.Id), "EUR", Now);
        for (int line = 1; line < OrderLimits.MaxLines; line++)
            _carts.Held.Set(ProductId.New(), 1m, "EUR", Now);

        RunningOutAdded added = await AddAsync();

        added.Added.ShouldBe([milk]);
        added.LeftOut.ShouldBe([bread]);
        _carts.Held.Lines.Count.ShouldBe(OrderLimits.MaxLines);
    }

    /// <summary>A product bought three times ten days apart, and on sale.</summary>
    private ProductId Regular(int boughtDaysAgo, decimal quantity, decimal step = 1m)
    {
        ProductId product = ProductId.New();
        DateTimeOffset last = Now.AddDays(-boughtDaysAgo);
        _profile.Products.Add(
            new RegularPurchase(product, 3, last.AddDays(-20), last, quantity, last.AddDays(10)));
        _prices[product] = new PricedProduct(Money.Of(2m, "EUR"), UnitsOfMeasure.Piece, step, 0m);

        return product;
    }

    private async Task<RunningOutAdded> AddAsync() =>
        (await new AddRunningOutHandler(
                _carts,
                _profile,
                new Prices(_prices),
                new Erasures(),
                new RegularPurchaseOptions(),
                Customer,
                new FixedClock())
            .HandleAsync(new AddRunningOutCommand("EUR"), TestContext.Current.CancellationToken)).Value;

    private sealed class Carts : ICartRepository
    {
        public Cart? Held { get; set; }

        public Task<Cart?> GetAsync(CustomerId customer, CancellationToken ct) => Task.FromResult(Held);

        public void Add(Cart cart) => Held = cart;
    }

    private sealed class Profile : IRegularPurchaseReader
    {
        public List<RegularPurchase> Products { get; } = [];

        public Task<RegularPurchaseProfile> GetAsync(CustomerId customer, CancellationToken ct) =>
            Task.FromResult(
                new RegularPurchaseProfile(
                    Recorded: true,
                    [.. Products.Select(p => new NamedRegularPurchase(p, null, UnitsOfMeasure.Piece))]));
    }

    private sealed class Prices(Dictionary<ProductId, PricedProduct> prices) : IProductPriceReader
    {
        public Task<IReadOnlyDictionary<ProductId, PricedProduct>> GetAsync(
            IReadOnlyCollection<ProductId> productIds,
            string currency,
            CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<ProductId, PricedProduct>>(
                prices.Where(p => productIds.Contains(p.Key)).ToDictionary());
    }

    private sealed class Erasures : IPersonalDataErasureRepository
    {
        public Task LockSubjectAsync(Guid subjectId, CancellationToken ct) => Task.CompletedTask;

        public Task<PersonalDataErasure?> GetAsync(Guid requestId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<bool> IsClosedAsync(Guid requestId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> RequestsErasingAsync(
            Guid subjectId,
            DateTimeOffset sourcedAt,
            CancellationToken ct) =>
            throw new NotSupportedException();

        public void Add(PersonalDataErasure erasure) => throw new NotSupportedException();

        public Task KeySubjectAsync(PersonalDataErasure erasure, Guid subjectId, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

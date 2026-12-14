using Common.Application;
using Common.Domain;
using Ordering.Application.Orders;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.Pricing;
using Ordering.Application.Orders.QuoteOrder;
using Ordering.Application.Privacy;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>The quote and the order over one pricer: what each charge is, and what is refused (ADR-345).</summary>
public class OrderPricingTests
{
    private static readonly Guid Cheese = Guid.CreateVersion7();

    private static readonly Guid Lamp = Guid.CreateVersion7();

    private static readonly AddressDto Home = new("1 Test Street", null, "Almaty", "050000", "KZ");

    private readonly TaxOptions _tax = new()
    {
        DefaultCategory = "ordinary",
        Rates = { ["ordinary"] = 0.2m, ["untaxed"] = 0m }
    };

    private readonly PricingOptions _pricing = new()
    {
        TipTaxCategory = "untaxed",
        Delivery = new DeliveryPricingOptions
        {
            Charges = { ["EUR"] = new DeliveryCharge { Amount = 6m, WaivedAbove = 50m } }
        }
    };

    private readonly Orders _orders = new();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_quote_and_the_order_placed_from_the_same_content_come_to_the_same_figures(bool pricesIncludeTax)
    {
        _tax.PricesIncludeTax = pricesIncludeTax;
        PlaceOrderItem[] items = [new(Cheese, 1.2m), new(Lamp, 1m), new(Cheese, 0.4m)];

        OrderQuote quote = (await QuoteAsync(new QuoteOrderQuery(items, Home, "eur", Tip: 1.5m))).Value;
        Guid id = (await PlaceAsync(
            Command(items) with { Tip = 1.5m, QuotedTotal = quote.Total, QuotedUpperBound = quote.UpperBound })).Value;

        Order order = _orders.Added.ShouldHaveSingleItem();
        order.Id.Value.ShouldBe(id);
        quote.Currency.ShouldBe("EUR");
        quote.PricesIncludeTax.ShouldBe(pricesIncludeTax);
        quote.Subtotal.ShouldBe(order.Subtotal.Amount);
        quote.Discount.ShouldBe(0m);
        quote.ChargesTotal.ShouldBe(order.ChargesTotal.Amount);
        quote.Tax.ShouldBe(order.TaxTotal.Amount);
        quote.Total.ShouldBe(order.Total.Amount);
        quote.UpperBound.ShouldBe(order.AuthorisationAmount.Amount);
        quote.UpperBound.ShouldBeGreaterThan(quote.Total, "the cheese may be packed above what was asked for");
        quote.Lines.Select(l => (l.ProductId, l.Quantity, l.LineTotal, l.Tax)).ShouldBe(
            order.Lines.Select(l => (l.ProductId.Value, l.Quantity, l.LineTotal.Amount, l.TaxAmount.Amount)));
        quote.Charges.Select(c => (c.Kind, c.Amount, c.Tax)).ShouldBe(
            order.Charges.Select(c => (c.Id.Value, c.Amount.Amount, c.TaxAmount.Amount)));
    }

    [Fact]
    public async Task A_quote_shows_each_line_and_charge_with_its_tax_and_adds_them_up()
    {
        OrderQuote quote = (await QuoteAsync(
            new QuoteOrderQuery([new(Cheese, 1m), new(Lamp, 1m)], Home, "EUR", Tip: 1.5m))).Value;

        quote.Lines.ShouldBe(
            [
                new QuotedLine(Cheese, "Moon cheese", "KGM", 1m, 12m, 12m, 0m, 2m, 0.2m),
                new QuotedLine(Lamp, null, UnitsOfMeasure.Piece, 1m, 30m, 30m, 0m, 5m, 0.2m)
            ]);
        quote.Charges.ShouldBe(
            [new QuotedCharge("delivery", 6m, 0m, 1m, 0.2m), new QuotedCharge("tip", 1.5m, 0m, 0m, 0m)]);
        quote.Subtotal.ShouldBe(42m);
        quote.ChargesTotal.ShouldBe(7.5m);
        quote.Tax.ShouldBe(8m);
        quote.Total.ShouldBe(49.5m);
        quote.UpperBound.ShouldBe(50.7m);
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task Delivery_is_waived_above_the_threshold_and_not_at_it(int tenEuroParts, bool charged)
    {
        _prices[new ProductId(Lamp)] = _prices[new ProductId(Lamp)] with { UnitPrice = Money.Of(10m, "EUR") };

        OrderQuote quote =
            (await QuoteAsync(new QuoteOrderQuery([new(Lamp, tenEuroParts)], Home, "EUR"))).Value;

        quote.Charges.Any(c => c.Kind == "delivery").ShouldBe(charged);
    }

    [Fact]
    public async Task A_deployment_that_charges_nothing_for_delivery_quotes_the_goods_alone_in_any_currency()
    {
        _pricing.Delivery = new DeliveryPricingOptions();

        OrderQuote quote = (await QuoteAsync(new QuoteOrderQuery([new(Lamp, 1m)], Home, "EUR", Tip: 0m))).Value;

        quote.Charges.ShouldBeEmpty();
        quote.Total.ShouldBe(30m);
    }

    [Fact]
    public async Task A_currency_with_no_delivery_charge_stated_is_refused_and_one_stated_as_zero_is_not()
    {
        _pricing.Delivery = new DeliveryPricingOptions { Charges = { ["KZT"] = new DeliveryCharge { Amount = 900m } } };
        QuoteOrderQuery query = new([new(Lamp, 1m)], Home, "EUR");

        (await QuoteAsync(query)).Error.Code.ShouldBe("order.delivery_unpriced");

        _pricing.Delivery.Charges["EUR"] = new DeliveryCharge { Amount = 0m };
        (await QuoteAsync(query)).Value.Charges.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_code_is_refused_by_the_quote_and_by_the_order_which_is_not_placed()
    {
        Error quoted = (await QuoteAsync(new QuoteOrderQuery([new(Lamp, 1m)], Home, "EUR", ["SPRING"]))).Error;
        Error placed = (await PlaceAsync(Command([new(Lamp, 1m)]) with { Codes = ["SPRING"] })).Error;

        quoted.Code.ShouldBe("order.code_unknown");
        quoted.Description.ShouldContain("SPRING");
        placed.ShouldBe(quoted);
        _orders.Added.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(17.99, null)]
    [InlineData(null, 19.19)]
    [InlineData(18d, 19.19)]
    public async Task An_order_that_costs_more_than_the_customer_was_shown_is_refused_with_its_figures(
        double? total,
        double? upperBound)
    {
        Error error = (await PlaceAsync(
            Command([new(Cheese, 1m)]) with
            {
                QuotedTotal = (decimal?)total,
                QuotedUpperBound = (decimal?)upperBound
            })).Error;

        error.Code.ShouldBe("order.total_changed");
        error.Type.ShouldBe(ErrorType.Rule);
        error.Description.ShouldContain("18.00 EUR");
        error.Description.ShouldContain("19.20 EUR");
        _orders.Added.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(18d, 19.2)]
    [InlineData(25d, 30d)]
    public async Task An_order_that_costs_what_was_shown_or_less_is_placed_at_its_own_figures(
        double? total,
        double? upperBound)
    {
        (await PlaceAsync(
            Command([new(Cheese, 1m)]) with
            {
                QuotedTotal = (decimal?)total,
                QuotedUpperBound = (decimal?)upperBound
            })).IsSuccess.ShouldBeTrue();

        _orders.Added.ShouldHaveSingleItem().Total.ShouldBe(Money.Of(18m, "EUR"));
    }

    [Fact]
    public async Task A_tip_that_takes_the_order_to_the_ceiling_is_refused_like_goods_that_do()
    {
        Result<Guid> placed = await PlaceAsync(
            Command([new(Lamp, 1m)]) with { Tip = OrderAmounts.Ceiling - 1m });

        placed.Error.ShouldBe(OrderErrors.TotalBeyondCeiling);
        _orders.Added.ShouldBeEmpty();
    }

    private readonly Dictionary<ProductId, PricedProduct> _prices = new()
    {
        [new ProductId(Cheese)] = new(Money.Of(12m, "EUR"), "KGM", 0.1m, 0.1m, "Moon cheese"),
        [new ProductId(Lamp)] = new(Money.Of(30m, "EUR"), UnitsOfMeasure.Piece, 1m, 0m)
    };

    private static PlaceOrderCommand Command(IReadOnlyList<PlaceOrderItem> items) =>
        new(Guid.CreateVersion7(), items, Home, "EUR");

    private OrderPricer Pricer() => new(new Prices(_prices), new BuiltInPricing(_pricing), _tax, _pricing);

    private Task<Result<OrderQuote>> QuoteAsync(QuoteOrderQuery query) =>
        new QuoteOrderHandler(Pricer(), TimeProvider.System)
            .HandleAsync(query, TestContext.Current.CancellationToken);

    private Task<Result<Guid>> PlaceAsync(PlaceOrderCommand command) =>
        new PlaceOrderHandler(
            _orders,
            Pricer(),
            new NobodyErased(),
            new TestUser(Guid.CreateVersion7()),
            TimeProvider.System).HandleAsync(command, TestContext.Current.CancellationToken);

    private sealed class Prices(Dictionary<ProductId, PricedProduct> prices) : IProductPriceReader
    {
        public Task<IReadOnlyDictionary<ProductId, PricedProduct>> GetAsync(
            IReadOnlyCollection<ProductId> productIds,
            string currency,
            CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<ProductId, PricedProduct>>(
                prices.Where(p => productIds.Contains(p.Key)).ToDictionary());
    }

    private sealed class Orders : IOrderRepository
    {
        public List<Order> Added { get; } = [];

        public Task<Order?> GetAsync(OrderId id, CancellationToken ct) => throw new NotSupportedException();

        public void Add(Order order) => Added.Add(order);
    }

    private sealed class NobodyErased : IPersonalDataErasureRepository
    {
        public Task<PersonalDataErasure?> GetAsync(Guid requestId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<bool> IsClosedAsync(Guid requestId, CancellationToken ct) => throw new NotSupportedException();

        public Task LockSubjectAsync(Guid subjectId, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<Guid>> RequestsErasingAsync(
            Guid subjectId,
            DateTimeOffset sourcedAt,
            CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public void Add(PersonalDataErasure erasure) => throw new NotSupportedException();
    }
}

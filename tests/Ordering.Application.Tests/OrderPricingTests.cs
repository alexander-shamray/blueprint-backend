using Common.Application;
using Common.Domain;
using Common.TestSupport;
using Ordering.Application.Orders;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.Pricing;
using Ordering.Application.Orders.QuoteOrder;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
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

    private readonly StatedPriceHold _hold = new();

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
    public async Task A_quote_refused_for_want_of_a_price_names_each_product_that_has_none_and_no_other()
    {
        Guid chair = Guid.CreateVersion7();
        Guid desk = Guid.CreateVersion7();

        Error refused = (await QuoteAsync(
            new QuoteOrderQuery([new(chair, 1m), new(Lamp, 1m), new(desk, 2m), new(chair, 1m)], Home, "EUR"))).Error;

        refused.Code.ShouldBe("order.products_unavailable");
        refused.Description.ShouldBe($"No price for 2 product(s): {chair}, {desk}.");
        refused.About.ShouldNotBeNull().Ids.ShouldBe([chair, desk]);
    }

    [Fact]
    public async Task A_code_is_refused_by_the_quote_and_by_the_order_which_is_not_placed()
    {
        Error quoted = (await QuoteAsync(new QuoteOrderQuery([new(Lamp, 1m)], Home, "EUR", ["SPRING"]))).Error;
        Error placed = (await PlaceAsync(Command([new(Lamp, 1m)]) with { Codes = ["SPRING"] })).Error;

        quoted.Code.ShouldBe("order.code_unknown");
        quoted.Description.ShouldContain("SPRING");
        placed.ShouldBeEquivalentTo(quoted);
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

    [Fact]
    public async Task Discounts_come_off_what_they_name_and_the_quote_and_the_order_agree_on_them()
    {
        _step = new Step(
            new PricingAnswer(
                [new PricedCharge(ChargeKind.Delivery, Money.Of(6m, "EUR"), "ordinary")],
                [
                    new DiscountItem("promotion", Money.Of(2m, "EUR"), new ProductId(Cheese)),
                    new DiscountItem("loyalty", Money.Of(6m, "EUR"), Charge: ChargeKind.Delivery),
                    new DiscountItem("voucher", Money.Of(4m, "EUR"))
                ]));
        PlaceOrderItem[] items = [new(Cheese, 1m), new(Lamp, 1m)];

        OrderQuote quote = (await QuoteAsync(new QuoteOrderQuery(items, Home, "EUR", ["SPRING"]))).Value;
        (await PlaceAsync(
            Command(items) with
            {
                Codes = ["SPRING"],
                QuotedTotal = quote.Total,
                QuotedUpperBound = quote.UpperBound
            })).IsSuccess.ShouldBeTrue();

        // 2 off the cheese, then 4 between the 10 and the 30 left: 1 and 3.
        quote.Lines.Select(l => (l.ProductId, l.Discount)).ShouldBe([(Cheese, 3m), (Lamp, 3m)]);
        quote.Charges.ShouldHaveSingleItem().Discount.ShouldBe(6m);
        quote.Discount.ShouldBe(12m);
        quote.Total.ShouldBe(36m);
        Order order = _orders.Added.ShouldHaveSingleItem();
        order.Total.Amount.ShouldBe(quote.Total);
        order.DiscountTotal.Amount.ShouldBe(quote.Discount);
        order.AuthorisationAmount.Amount.ShouldBe(quote.UpperBound);
    }

    [Fact]
    public async Task The_step_is_told_the_customer_the_merged_lines_the_destination_and_each_code_once()
    {
        Step step = new(new PricingAnswer([], []));
        _step = step;
        AddressDto address = Home with { Country = "kz", Latitude = 43.25m, Longitude = 76.9m };

        await QuoteAsync(
            new QuoteOrderQuery([new(Cheese, 1.2m), new(Cheese, 0.3m)], address, "eur", ["A", "B", "A"], Tip: 5m));

        PricingRequest asked = step.Asked.ShouldHaveSingleItem();
        asked.Customer.ShouldBe(new CustomerId(Customer.Id));
        asked.Lines.ShouldBe([new PricingLine(new ProductId(Cheese), 1.5m, "KGM", Money.Of(18m, "EUR"))]);
        asked.Subtotal.ShouldBe(Money.Of(18m, "EUR"), "a tip is no part of what is priced");
        asked.Destination.ShouldBe(new PricingDestination("050000", "Almaty", "KZ", 43.25m, 76.9m));
        asked.Codes.ShouldBe(["A", "B"]);
    }

    [Fact]
    public async Task A_caller_whose_subject_is_no_customer_id_is_still_quoted()
    {
        Step step = new(new PricingAnswer([], []));
        _step = step;

        (await QuoteAsync(new QuoteOrderQuery([new(Lamp, 1m)], Home, "EUR"), TestUser.Nobody))
            .IsSuccess.ShouldBeTrue();

        step.Asked.ShouldHaveSingleItem().Customer.ShouldBeNull();
    }

    [Fact]
    public async Task An_order_is_placed_under_the_id_its_discounts_were_reserved_for_and_keeps_them()
    {
        Step step = new(new PricingAnswer([], [new DiscountItem("promotion", Money.Of(2m, "EUR"))]));
        _step = step;

        await QuoteAsync(new QuoteOrderQuery([new(Lamp, 1m)], Home, "EUR", ["SPRING"]));
        step.Reserved.ShouldBeEmpty("a quote reserves nothing");
        Guid id = (await PlaceAsync(Command([new(Lamp, 1m)]) with { Codes = ["SPRING"] })).Value;

        step.Reserved.ShouldHaveSingleItem().Value.ShouldBe(id);
        step.Kept.ShouldBe(step.Reserved);
        step.GivenBack.ShouldBeEmpty();
        _orders.Added.ShouldHaveSingleItem().Id.Value.ShouldBe(id);
    }

    [Fact]
    public async Task An_order_refused_after_it_was_priced_gives_its_reservation_back()
    {
        Step step = new(new PricingAnswer([], []));
        _step = step;

        (await PlaceAsync(Command([new(Lamp, 1m)]) with { QuotedTotal = 1m })).Error.Code
            .ShouldBe("order.total_changed");

        step.Kept.ShouldBeEmpty();
        step.GivenBack.ShouldBe(step.Reserved);
        step.GivenBack.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_placement_that_throws_gives_its_reservation_back()
    {
        Step step = new(new PricingAnswer([], []));
        _step = step;

        await Should.ThrowAsync<CustomerLockNotTakenException>(() =>
            new PlaceOrderPricing(Pricer(), step, new PricedOrderContext(), new NoMarkers(), new IdempotencyContext())
                .HandleAsync(
                    Command([new(Lamp, 1m)]),
                    () => throw new CustomerLockNotTakenException("held", new TimeoutException()),
                    TestContext.Current.CancellationToken));

        step.GivenBack.ShouldBe(step.Reserved);
        step.GivenBack.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_order_whose_reservation_was_given_back_first_is_not_placed()
    {
        _step = new Step(new PricingAnswer([], [])) { Lost = true };

        (await PlaceAsync(Command([new(Lamp, 1m)]))).Error.ShouldBe(OrderErrors.PricingUnavailable);

        _orders.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_order_keeps_the_hold_it_was_placed_under_when_the_rules_change()
    {
        _hold.Current = PriceHoldRules.Off with { Enabled = true, DefaultWindow = TimeSpan.FromMinutes(20) };
        await PlaceAsync(Command([new(Lamp, 1m)]));
        _hold.Current = _hold.Current with { DefaultWindow = TimeSpan.FromMinutes(10) };
        await PlaceAsync(Command([new(Lamp, 1m)]));
        _hold.Current = PriceHoldRules.Off;
        await PlaceAsync(Command([new(Lamp, 1m)]));

        _orders.Added.Select(order => order.PriceWindow)
            .ShouldBe([TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(10), null]);
    }

    [Fact]
    public async Task A_total_the_customer_was_not_shown_is_refused_with_the_hold_on_too()
    {
        _hold.Current = PriceHoldRules.Off with { Enabled = true };

        (await PlaceAsync(Command([new(Lamp, 1m)]) with { QuotedTotal = 1m })).Error.Code
            .ShouldBe("order.total_changed");

        _orders.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_order_that_reaches_its_handler_unpriced_is_a_fault_and_not_an_order()
    {
        PlaceOrderHandler handler = new(
            _orders,
            new PricedOrderContext(),
            new BuiltInPricing(_pricing),
            new NobodyErased(),
            new NoCarts(),
            Customer,
            _hold,
            TimeProvider.System);

        await Should.ThrowAsync<InvariantViolationException>(
            () => handler.HandleAsync(Command([new(Lamp, 1m)]), TestContext.Current.CancellationToken));

        _orders.Added.ShouldBeEmpty();
    }

    private readonly Dictionary<ProductId, PricedProduct> _prices = new()
    {
        [new ProductId(Cheese)] = new(Money.Of(12m, "EUR"), "KGM", 0.1m, 0.1m, "Moon cheese"),
        [new ProductId(Lamp)] = new(Money.Of(30m, "EUR"), UnitsOfMeasure.Piece, 1m, 0m)
    };

    private static PlaceOrderCommand Command(IReadOnlyList<PlaceOrderItem> items) =>
        new(Guid.CreateVersion7(), items, Home, "EUR");

    private static readonly TestUser Customer = new(Guid.CreateVersion7());

    private IPricingStep? _step;

    private IPricingStep Asked => _step ?? new BuiltInPricing(_pricing);

    private OrderPricer Pricer(ICurrentUser? caller = null) =>
        new(new Prices(_prices), Asked, caller ?? Customer, _tax, _pricing);

    private Task<Result<OrderQuote>> QuoteAsync(QuoteOrderQuery query, ICurrentUser? caller = null) =>
        new QuoteOrderHandler(Pricer(caller), TimeProvider.System)
            .HandleAsync(query, TestContext.Current.CancellationToken);

    /// <summary>The handler behind the behaviour that prices for it, as the pipeline runs the two (§6.3).</summary>
    private Task<Result<Guid>> PlaceAsync(PlaceOrderCommand command)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        PricedOrderContext pricing = new();
        PlaceOrderHandler handler =
            new(_orders, pricing, Asked, new NobodyErased(), new NoCarts(), Customer, _hold, TimeProvider.System);

        return new PlaceOrderPricing(Pricer(), Asked, pricing, new NoMarkers(), new IdempotencyContext())
            .HandleAsync(command, () => handler.HandleAsync(command, ct), ct);
    }

    /// <summary>Answers what a test hands it, and keeps what it was asked.</summary>
    private sealed class Step(PricingAnswer answer) : IPricingStep
    {
        public List<PricingRequest> Asked { get; } = [];

        public Task<Result<PricingAnswer>> QuoteAsync(PricingRequest request, CancellationToken ct)
        {
            Asked.Add(request);
            return Task.FromResult(Result.Success(answer));
        }

        /// <summary>Whether what it reserves is given back before the order can keep it.</summary>
        public bool Lost { get; init; }

        public List<OrderId> Reserved { get; } = [];

        public List<OrderId> Kept { get; } = [];

        public List<OrderId> GivenBack { get; } = [];

        public Task<Result<PricingAnswer>> ReserveAsync(OrderId order, PricingRequest request, CancellationToken ct)
        {
            Reserved.Add(order);
            return QuoteAsync(request, ct);
        }

        public Task<bool> KeepAsync(OrderId order, CancellationToken ct)
        {
            if (!Lost)
                Kept.Add(order);
            return Task.FromResult(!Lost);
        }

        public Task GiveBackAsync(OrderId order)
        {
            GivenBack.Add(order);
            return Task.CompletedTask;
        }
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

    private sealed class Orders : IOrderRepository
    {
        public List<Order> Added { get; } = [];

        public Task<Order?> GetAsync(OrderId id, CancellationToken ct) => throw new NotSupportedException();

        public void Add(Order order) => Added.Add(order);
    }

    /// <summary>No order here names a cart, so none may be asked for.</summary>
    private sealed class NoCarts : ICartRepository
    {
        public Task<Cart?> GetAsync(CustomerId customer, CancellationToken ct) => throw new NotSupportedException();

        public void Add(Cart cart) => throw new NotSupportedException();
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

        public Task KeySubjectAsync(PersonalDataErasure erasure, Guid subjectId, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}

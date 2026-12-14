using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Common.TestSupport;
using Ordering.Application.Carts;
using Ordering.Application.Carts.EmptyCart;
using Ordering.Application.Carts.GetCart;
using Ordering.Application.Carts.RemoveCartLine;
using Ordering.Application.Carts.SetCartLine;
using Ordering.Application.Carts.SetCartTerms;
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

/// <summary>The cart's view over the order's own pricer, its changes, and the order placed from it (ADR-349).</summary>
public class CartTests
{
    private static readonly Guid Cheese = Guid.CreateVersion7();

    private static readonly Guid Lamp = Guid.CreateVersion7();

    private static readonly Guid Gone = Guid.CreateVersion7();

    private static readonly TestUser Customer = new(Guid.CreateVersion7());

    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private readonly Carts _carts = new();

    private readonly Erasures _erasures = new();

    private readonly Orders _orders = new();

    private readonly PricingOptions _pricing = new()
    {
        Delivery = new DeliveryPricingOptions { Charges = { ["EUR"] = new DeliveryCharge { Amount = 6m } } }
    };

    private readonly Dictionary<ProductId, PricedProduct> _prices = new()
    {
        [new ProductId(Cheese)] = new(Money.Of(12m, "EUR"), "KGM", 0.1m, 0.1m, "Moon cheese"),
        [new ProductId(Lamp)] = new(Money.Of(30m, "EUR"), UnitsOfMeasure.Piece, 1m, 0m)
    };

    private IPricingStep? _step;

    [Fact]
    public async Task A_cart_comes_to_what_the_order_of_its_lines_is_quoted()
    {
        await SetAsync(Cheese, 1.5m);
        await SetAsync(Lamp, 1m);

        CartView view = await ViewAsync();
        OrderQuote quote = (await new QuoteOrderHandler(Pricer(), TimeProvider.System).HandleAsync(
            new QuoteOrderQuery(
                [new(Cheese, 1.5m), new(Lamp, 1m)],
                new AddressDto("1 Test Street", null, "Almaty", "050000", "KZ"),
                "EUR"),
            Ct)).Value;

        view.Version.ShouldBe(2);
        view.Problem.ShouldBeNull();
        view.Quote.ShouldNotBeNull();
        view.Quote.Total.ShouldBe(54m);
        view.Quote.UpperBound.ShouldBe(quote.UpperBound);
        view.Quote.Lines.ShouldBe(quote.Lines);
        view.Quote.Charges.ShouldBe(quote.Charges);
        view.Lines.ShouldBe(
            [
                new CartLineView(Cheese, 1.5m, "available", "Moon cheese", "KGM", 0.1m, 12m),
                new CartLineView(Lamp, 1m, "available", null, UnitsOfMeasure.Piece, 1m, 30m)
            ]);
    }

    [Fact]
    public async Task A_line_no_order_would_take_says_why_and_is_in_no_figure()
    {
        Guid crumb = Guid.CreateVersion7();
        _prices[new ProductId(crumb)] = new(Money.Of(0.01m, "EUR"), "KGM", 0.1m, 0m);
        await SetAsync(Lamp, 1m);
        await SetAsync(Cheese, 0.25m);
        await SetAsync(Gone, 1m);
        await SetAsync(crumb, 0.1m);

        CartView view = await ViewAsync();

        view.Lines.Select(l => l.Availability).ShouldBe(
            ["available", "quantity_off_step", "unavailable", "quantity_below_minor_unit"]);
        view.Lines[2].ShouldBe(new CartLineView(Gone, 1m, "unavailable", null, null, null, null));
        view.Quote.ShouldNotBeNull().Lines.ShouldHaveSingleItem().ProductId.ShouldBe(Lamp);
        view.Quote.Subtotal.ShouldBe(30m);
    }

    [Fact]
    public async Task A_cart_with_no_available_line_is_shown_with_no_figure()
    {
        await SetAsync(Gone, 1m);

        CartView view = await ViewAsync();

        view.Lines.ShouldHaveSingleItem();
        view.Quote.ShouldBeNull();
        view.Problem.ShouldBeNull();
    }

    [Fact]
    public async Task A_code_the_pricing_step_refuses_leaves_the_goods_priced_and_says_so()
    {
        await SetAsync(Lamp, 1m);
        await TermsAsync(new SetCartTermsCommand("EUR", ["SPRING"]));

        CartView view = await ViewAsync();

        view.Codes.ShouldBe(["SPRING"]);
        view.Problem.ShouldNotBeNull().Code.ShouldBe("order.code_unknown");
        view.Quote.ShouldNotBeNull().Total.ShouldBe(30m);
        view.Quote.Charges.ShouldBeEmpty("a charge nobody answered is not guessed");
    }

    [Fact]
    public async Task A_cart_beyond_what_an_order_records_is_shown_with_its_problem_and_no_figure()
    {
        _pricing.Delivery = new DeliveryPricingOptions();
        _prices[new ProductId(Lamp)] = new(
            Money.Of(OrderAmounts.Ceiling - 1m, "EUR"),
            UnitsOfMeasure.Piece,
            1m,
            0m);
        await SetAsync(Lamp, 2m);

        CartView view = await ViewAsync();

        view.Quote.ShouldBeNull();
        view.Problem.ShouldNotBeNull().Code.ShouldBe("order.total_beyond_ceiling");
    }

    [Fact]
    public async Task The_pricing_step_is_told_the_destination_once_the_cart_has_one()
    {
        Step step = new();
        _step = step;
        await SetAsync(Lamp, 1m);
        await ViewAsync();
        await TermsAsync(new SetCartTermsCommand("EUR", ["SPRING"], new CartDestination("050000", "Almaty", "kz")));

        await ViewAsync();

        step.Asked.Select(r => r.Destination).ShouldBe(
            [null, new PricingDestination("050000", "Almaty", "KZ", null, null)]);
        step.Asked[1].Codes.ShouldBe(["SPRING"]);
        step.Asked[1].Customer.ShouldBe(new CustomerId(Customer.Id));
    }

    [Fact]
    public async Task A_customer_with_no_cart_and_a_subject_that_is_no_guid_are_shown_an_empty_one()
    {
        (await ViewAsync()).Version.ShouldBe(0);
        (await ViewAsync(TestUser.Nobody)).Lines.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_full_cart_takes_a_new_quantity_and_no_new_product()
    {
        for (int i = 1; i < OrderLimits.MaxLines; i++)
            (await SetAsync(Guid.CreateVersion7(), 1m)).IsSuccess.ShouldBeTrue();
        (await SetAsync(Lamp, 1m)).IsSuccess.ShouldBeTrue();

        (await SetAsync(Cheese, 1m)).Error.Code.ShouldBe("cart.full");
        (await SetAsync(Lamp, 2m)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Every_change_holds_the_customers_lock_and_one_to_no_cart_makes_none()
    {
        await new RemoveCartLineHandler(_carts, _erasures, Customer, TimeProvider.System)
            .HandleAsync(new RemoveCartLineCommand(Lamp), Ct);
        await new EmptyCartHandler(_carts, _erasures, Customer, TimeProvider.System)
            .HandleAsync(new EmptyCartCommand(), Ct);
        _carts.Held.ShouldBeNull();

        await SetAsync(Lamp, 1m);
        await TermsAsync(new SetCartTermsCommand("EUR"));

        _erasures.Locked.ShouldBe([Customer.Id, Customer.Id, Customer.Id, Customer.Id]);
    }

    [Fact]
    public async Task An_order_at_the_carts_version_is_placed_and_empties_it()
    {
        await SetAsync(Cheese, 1.5m);
        await SetAsync(Lamp, 1m);

        // One product in two lines, as the order merges them (ADR-045).
        Result<Guid> placed = await PlaceAsync([new(Lamp, 1m), new(Cheese, 1m), new(Cheese, 0.5m)], version: 2);

        placed.IsSuccess.ShouldBeTrue();
        _orders.Added.ShouldHaveSingleItem();
        Cart cart = _carts.Held.ShouldNotBeNull();
        cart.Lines.ShouldBeEmpty();
        cart.Version.ShouldBe(3);

        // A second submission of the same cart, under a key of its own.
        (await PlaceAsync([new(Cheese, 1.5m), new(Lamp, 1m)], version: 2)).Error.Code.ShouldBe("order.cart_changed");
        _orders.Added.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_order_from_a_stale_cart_is_refused_with_each_line_that_changed()
    {
        await SetAsync(Cheese, 1.5m);
        await SetAsync(Gone, 1m);
        await new RemoveCartLineHandler(_carts, _erasures, Customer, TimeProvider.System)
            .HandleAsync(new RemoveCartLineCommand(Gone), Ct);
        await SetAsync(Lamp, 1m);
        await SetAsync(Cheese, 2m);

        // The removed product has no price, so the order asks for one that has.
        Guid chair = Guid.CreateVersion7();
        _prices[new ProductId(chair)] = _prices[new ProductId(Lamp)];
        Error refused = (await PlaceAsync([new(Cheese, 1.5m), new(chair, 1m)], version: 2)).Error;

        refused.Code.ShouldBe("order.cart_changed");
        refused.Type.ShouldBe(ErrorType.Rule);
        refused.Description.ShouldBe(
            $"The cart is now at version 5: {Lamp} was added at 1, {chair} was removed, {Cheese} is now at 2.");
        _orders.Added.ShouldBeEmpty();
        _carts.Held.ShouldNotBeNull().Lines.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_cart_that_moved_and_kept_its_lines_is_still_stale()
    {
        await SetAsync(Lamp, 1m);
        await TermsAsync(new SetCartTermsCommand("EUR", ["SPRING"]));

        (await PlaceAsync([new(Lamp, 1m)], version: 1)).Error.Description
            .ShouldBe("The cart is now at version 2: its lines are the order's.");
    }

    [Fact]
    public async Task An_order_that_names_no_cart_leaves_it_alone()
    {
        await SetAsync(Cheese, 1m);

        (await PlaceAsync([new(Lamp, 1m)], version: null)).IsSuccess.ShouldBeTrue();

        _carts.Held.ShouldNotBeNull().Lines.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_order_that_costs_more_than_its_quote_keeps_the_cart()
    {
        await SetAsync(Lamp, 1m);

        (await PlaceAsync([new(Lamp, 1m)], version: 1, quotedTotal: 1m)).Error.Code.ShouldBe("order.total_changed");

        _carts.Held.ShouldNotBeNull().Version.ShouldBe(1);
    }

    [Fact]
    public void A_change_is_refused_for_what_no_order_could_hold()
    {
        SetCartLineValidator line = new();
        line.Validate(new SetCartLineCommand(Lamp, 1m, "EUR")).IsValid.ShouldBeTrue();
        line.Validate(new SetCartLineCommand(Guid.Empty, 1m, "EUR")).IsValid.ShouldBeFalse();
        line.Validate(new SetCartLineCommand(Lamp, 0m, "EUR")).IsValid.ShouldBeFalse();
        line.Validate(new SetCartLineCommand(Lamp, OrderLimits.MaxQuantity + 1, "EUR")).IsValid.ShouldBeFalse();
        line.Validate(new SetCartLineCommand(Lamp, 1m, "EURO")).IsValid.ShouldBeFalse();

        SetCartTermsValidator terms = new();
        CartDestination home = new("050000", "Almaty", "KZ");
        terms.Validate(new SetCartTermsCommand("EUR")).IsValid.ShouldBeTrue();
        terms.Validate(new SetCartTermsCommand("EUR", ["SPRING"], home)).IsValid.ShouldBeTrue();
        terms.Validate(new SetCartTermsCommand("EUR", ["two\nlines"])).IsValid.ShouldBeFalse();
        terms.Validate(new SetCartTermsCommand("EUR", [null!])).IsValid.ShouldBeFalse();
        terms.Validate(
                new SetCartTermsCommand("EUR", [.. Enumerable.Repeat("A", PlaceOrderValidator.MaxCodes + 1)]))
            .IsValid.ShouldBeFalse();
        terms.Validate(new SetCartTermsCommand("EUR", null, home with { Country = "KAZ" })).IsValid.ShouldBeFalse();
        terms.Validate(new SetCartTermsCommand("EUR", null, home with { City = " " })).IsValid.ShouldBeFalse();
        terms.Validate(new SetCartTermsCommand("EUR", null, home with { PostalCode = null! }))
            .IsValid.ShouldBeFalse();
    }

    private Task<Result> SetAsync(Guid product, decimal quantity) =>
        new SetCartLineHandler(_carts, _erasures, Customer, TimeProvider.System)
            .HandleAsync(new SetCartLineCommand(product, quantity, "EUR"), Ct);

    private Task<Result> TermsAsync(SetCartTermsCommand command) =>
        new SetCartTermsHandler(_carts, _erasures, Customer, TimeProvider.System).HandleAsync(command, Ct);

    private Task<CartView> ViewAsync(ICurrentUser? caller = null) =>
        new GetCartHandler(_carts, new Prices(_prices), Pricer(), caller ?? Customer, TimeProvider.System)
            .HandleAsync(new GetCartQuery(), Ct);

    private OrderPricer Pricer() =>
        new(new Prices(_prices), _step ?? new BuiltInPricing(_pricing), Customer, new TaxOptions(), _pricing);

    private Task<Result<Guid>> PlaceAsync(
        IReadOnlyList<PlaceOrderItem> items,
        long? version,
        decimal? quotedTotal = null)
    {
        PlaceOrderCommand command = new(
            Guid.CreateVersion7(),
            items,
            new AddressDto("1 Test Street", null, "Almaty", "050000", "KZ"),
            "EUR",
            QuotedTotal: quotedTotal,
            CartVersion: version);
        PricedOrderContext pricing = new();
        PlaceOrderHandler handler =
            new(_orders, pricing, _erasures, _carts, Customer, TimeProvider.System);

        return new PlaceOrderPricing(Pricer(), pricing, new NoMarkers(), new IdempotencyContext())
            .HandleAsync(command, () => handler.HandleAsync(command, Ct), Ct);
    }

    /// <summary>One customer's cart, written through one port and read through the other, as the table is.</summary>
    private sealed class Carts : ICartRepository, ICartReader
    {
        public Cart? Held { get; private set; }

        Task<Cart?> ICartRepository.GetAsync(CustomerId customer, CancellationToken ct) => Task.FromResult(Held);

        Task<CartContents?> ICartReader.GetAsync(CustomerId customer, CancellationToken ct) =>
            Task.FromResult(
                Held is null
                    ? null
                    : new CartContents(Held.Version, Held.Currency, Held.Lines, Held.Codes, Held.Destination));

        public void Add(Cart cart) => Held = cart;
    }

    private sealed class Step : IPricingStep
    {
        public List<PricingRequest> Asked { get; } = [];

        public Task<Result<PricingAnswer>> QuoteAsync(PricingRequest request, CancellationToken ct)
        {
            Asked.Add(request);
            return Task.FromResult(Result.Success(new PricingAnswer([], [])));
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

    private sealed class Erasures : IPersonalDataErasureRepository
    {
        public List<Guid> Locked { get; } = [];

        public Task LockSubjectAsync(Guid subjectId, CancellationToken ct)
        {
            Locked.Add(subjectId);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Guid>> RequestsErasingAsync(
            Guid subjectId,
            DateTimeOffset sourcedAt,
            CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<PersonalDataErasure?> GetAsync(Guid requestId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<bool> IsClosedAsync(Guid requestId, CancellationToken ct) => throw new NotSupportedException();

        public void Add(PersonalDataErasure erasure) => throw new NotSupportedException();
    }
}

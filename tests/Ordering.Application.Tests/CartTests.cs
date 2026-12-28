using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Common.TestSupport;
using Ordering.Application.Carts;
using Ordering.Application.Carts.EmptyCart;
using Ordering.Application.Carts.GetCart;
using Ordering.Application.Carts.MergeVisitorCart;
using Ordering.Application.Carts.RemoveCartLine;
using Ordering.Application.Carts.SetCartLine;
using Ordering.Application.Carts.SetCartTerms;
using Ordering.Application.Carts.Visitors;
using Ordering.Application.Carts.Visitors.EmptyVisitorCart;
using Ordering.Application.Carts.Visitors.GetVisitorCart;
using Ordering.Application.Carts.Visitors.OpenVisitorCart;
using Ordering.Application.Carts.Visitors.RemoveVisitorCartLine;
using Ordering.Application.Carts.Visitors.SetVisitorCartLine;
using Ordering.Application.Carts.Visitors.SetVisitorCartTerms;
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
        view.Problem.RefusedCode.ShouldBe("SPRING");
        view.Problem.Reason.ShouldBeNull();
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
    public void A_token_is_256_random_bits_and_its_key_is_found_again_from_it_alone()
    {
        string token = VisitorToken.Mint();

        token.ShouldMatch("^[A-Za-z0-9_-]{43}$");
        VisitorToken.Mint().ShouldNotBe(token);
        VisitorToken.KeyOf(token).ShouldBe(VisitorToken.KeyOf(token));
        VisitorToken.KeyOf(token).ShouldNotBe(VisitorToken.KeyOf(token + "A"));
        VisitorToken.KeyOf("abc").Hash.ShouldBe("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD");
    }

    [Fact]
    public async Task A_visitors_cart_is_priced_for_nobody_even_where_the_caller_is_a_customer()
    {
        Step step = new();
        _step = step;
        string token = (await OpenAsync(Lamp, 2m)).Value;

        CartView view = await VisitorViewAsync(token);

        view.Quote.ShouldNotBeNull().Total.ShouldBe(60m);
        step.Asked.ShouldHaveSingleItem().Customer.ShouldBeNull();
    }

    [Fact]
    public async Task A_visitors_cart_changes_as_a_customers_does_under_its_own_token()
    {
        string token = (await OpenAsync(Cheese, 1m)).Value;
        VisitorCartKey key = VisitorToken.KeyOf(token);

        await VisitorSetAsync(key, Lamp, 1m);
        await new RemoveVisitorCartLineHandler(_carts, TimeProvider.System)
            .HandleAsync(new RemoveVisitorCartLineCommand(key, Cheese), Ct);
        await new SetVisitorCartTermsHandler(_carts, TimeProvider.System)
            .HandleAsync(new SetVisitorCartTermsCommand(key, "EUR", ["SPRING"], null), Ct);

        CartView view = await VisitorViewAsync(token);
        view.Version.ShouldBe(4);
        view.Lines.ShouldHaveSingleItem().ProductId.ShouldBe(Lamp);
        view.Codes.ShouldBe(["SPRING"]);

        await new EmptyVisitorCartHandler(_carts, TimeProvider.System)
            .HandleAsync(new EmptyVisitorCartCommand(key), Ct);
        (await VisitorViewAsync(token)).Version.ShouldBe(5);
        _erasures.Locked.ShouldBeEmpty("no customer's lock is anybody's to take for a visitor");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("no-such-token")]
    public async Task An_unknown_token_and_none_at_all_are_answered_alike_and_open_no_cart(string? token)
    {
        VisitorCartKey? key = token is null ? null : VisitorToken.KeyOf(token);

        (await VisitorSetAsync(key, Lamp, 1m)).Error.Code.ShouldBe("cart.not_found");
        (await new SetVisitorCartTermsHandler(_carts, TimeProvider.System)
            .HandleAsync(new SetVisitorCartTermsCommand(key, "EUR", null, null), Ct)).Error.Code
            .ShouldBe("cart.not_found");
        (await new RemoveVisitorCartLineHandler(_carts, TimeProvider.System)
            .HandleAsync(new RemoveVisitorCartLineCommand(key, Lamp), Ct)).IsSuccess.ShouldBeTrue();
        (await new EmptyVisitorCartHandler(_carts, TimeProvider.System)
            .HandleAsync(new EmptyVisitorCartCommand(key), Ct)).IsSuccess.ShouldBeTrue();
        CartView view = await new GetVisitorCartHandler(_carts, View()).HandleAsync(new GetVisitorCartQuery(key), Ct);

        view.Version.ShouldBe(0);
        view.Lines.ShouldBeEmpty();
        _carts.Visitors.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_merge_folds_the_visitors_cart_in_under_the_customers_lock_and_a_repeat_changes_nothing()
    {
        await SetAsync(Cheese, 1.5m);
        string token = (await OpenAsync(Cheese, 1m)).Value;
        await VisitorSetAsync(VisitorToken.KeyOf(token), Lamp, 1m);
        _erasures.Locked.Clear();

        CartLeftOut left = (await MergeAsync(token)).Value;

        left.Products.ShouldBeEmpty();
        Cart cart = _carts.Held.ShouldNotBeNull();
        cart.Lines.ShouldBe([new CartLine(new ProductId(Cheese), 1.5m), new CartLine(new ProductId(Lamp), 1m)]);
        _carts.Visitors.ShouldBeEmpty("its token names nothing from here on");
        long version = cart.Version;

        (await MergeAsync(token)).IsSuccess.ShouldBeTrue();
        (await MergeAsync(null)).IsSuccess.ShouldBeTrue();

        cart.Version.ShouldBe(version);
        _erasures.Locked.ShouldBe([Customer.Id, Customer.Id, Customer.Id]);
    }

    [Fact]
    public async Task A_customer_with_no_cart_is_given_the_visitors_and_one_with_no_visitors_is_given_none()
    {
        await MergeAsync("no-such-token");
        _carts.Held.ShouldBeNull();
        string token = (await OpenAsync(Lamp, 2m)).Value;

        await MergeAsync(token);

        Cart cart = _carts.Held.ShouldNotBeNull();
        cart.CustomerId.ShouldBe(new CustomerId(Customer.Id));
        cart.Currency.ShouldBe("EUR");
        cart.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(2m);
    }

    [Fact]
    public async Task A_full_cart_names_the_products_a_merge_left_out()
    {
        for (int i = 0; i < OrderLimits.MaxLines; i++)
            await SetAsync(Guid.CreateVersion7(), 1m);

        CartLeftOut left = (await MergeAsync((await OpenAsync(Lamp, 1m)).Value)).Value;

        left.Products.ShouldBe([new ProductId(Lamp)]);
        _carts.Held.ShouldNotBeNull().Lines.Count.ShouldBe(OrderLimits.MaxLines);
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
    public void A_visitors_change_is_held_to_the_same_bounds()
    {
        new OpenVisitorCartValidator().Validate(new OpenVisitorCartCommand(Lamp, 0m, "EUR")).IsValid.ShouldBeFalse();
        new OpenVisitorCartValidator().Validate(new OpenVisitorCartCommand(Lamp, 1m, "EUR")).IsValid.ShouldBeTrue();
        new SetVisitorCartLineValidator()
            .Validate(new SetVisitorCartLineCommand(null, Lamp, 1m, "EURO"))
            .IsValid.ShouldBeFalse();
        new SetVisitorCartTermsValidator()
            .Validate(new SetVisitorCartTermsCommand(null, "EUR", ["two\nlines"], null))
            .IsValid.ShouldBeFalse();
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
                new SetCartTermsCommand("EUR", [.. Enumerable.Repeat("", PlaceOrderValidator.MaxCodes + 1)]))
            .Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(SetCartTermsCommand.Codes));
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

    private Task<Result<string>> OpenAsync(Guid product, decimal quantity) =>
        new OpenVisitorCartHandler(_carts, TimeProvider.System)
            .HandleAsync(new OpenVisitorCartCommand(product, quantity, "EUR"), Ct);

    private Task<Result> VisitorSetAsync(VisitorCartKey? key, Guid product, decimal quantity) =>
        new SetVisitorCartLineHandler(_carts, TimeProvider.System)
            .HandleAsync(new SetVisitorCartLineCommand(key, product, quantity, "EUR"), Ct);

    private Task<CartView> VisitorViewAsync(string token) =>
        new GetVisitorCartHandler(_carts, View())
            .HandleAsync(new GetVisitorCartQuery(VisitorToken.KeyOf(token)), Ct);

    private Task<Result<CartLeftOut>> MergeAsync(string? token) =>
        new MergeVisitorCartHandler(_carts, _carts, _erasures, Customer, TimeProvider.System)
            .HandleAsync(new MergeVisitorCartCommand(token is null ? null : VisitorToken.KeyOf(token)), Ct);

    private Task<CartView> ViewAsync(ICurrentUser? caller = null) =>
        new GetCartHandler(_carts, View(), caller ?? Customer).HandleAsync(new GetCartQuery(), Ct);

    private CartPricer View() => new(new Prices(_prices), Pricer(), TimeProvider.System);

    private IPricingStep Asked => _step ?? new BuiltInPricing(_pricing);

    private OrderPricer Pricer() =>
        new(new Prices(_prices), Asked, Customer, new TaxOptions(), _pricing);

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
            new(_orders, pricing, Asked, _erasures, _carts, Customer, new StatedPriceHold(), TimeProvider.System);

        return new PlaceOrderPricing(Pricer(), Asked, pricing, new NoMarkers(), new IdempotencyContext())
            .HandleAsync(command, () => handler.HandleAsync(command, Ct), Ct);
    }

    /// <summary>One customer's cart and any visitor's, written through the ports and read through another, as the
    /// tables are.</summary>
    private sealed class Carts : ICartRepository, IVisitorCartRepository, ICartReader
    {
        public Dictionary<VisitorCartKey, VisitorCart> Visitors { get; } = [];

        public Cart? Held { get; private set; }

        Task<Cart?> ICartRepository.GetAsync(CustomerId customer, CancellationToken ct) => Task.FromResult(Held);

        Task<CartContents?> ICartReader.GetAsync(CustomerId customer, CancellationToken ct) =>
            Task.FromResult(Contents(Held));

        Task<CartContents?> ICartReader.GetAsync(VisitorCartKey visitor, CancellationToken ct) =>
            Task.FromResult(Contents(Visitors.GetValueOrDefault(visitor)));

        Task<VisitorCart?> IVisitorCartRepository.GetAsync(VisitorCartKey key, CancellationToken ct) =>
            Task.FromResult(Visitors.GetValueOrDefault(key));

        public void Add(Cart cart) => Held = cart;

        public void Add(VisitorCart cart) => Visitors.Add(cart.Key, cart);

        public void Remove(VisitorCart cart) => Visitors.Remove(cart.Key);

        private static CartContents? Contents(CartState? cart) =>
            cart is null
                ? null
                : new CartContents(cart.Version, cart.Currency, cart.Lines, cart.Codes, cart.Destination);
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

        public Task KeySubjectAsync(PersonalDataErasure erasure, Guid subjectId, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}

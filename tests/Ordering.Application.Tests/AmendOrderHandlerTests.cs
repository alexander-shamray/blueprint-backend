using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Ordering.Application.Orders;
using Ordering.Application.Orders.AmendOrder;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>ADR-319's command: which refusal §9.8 retries, and which it acks.</summary>
public class AmendOrderHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private readonly Dictionary<OrderId, Order> _orders = [];

    private readonly Dictionary<ProductId, PricedProduct> _prices = [];

    // The deployment's switch, off as it ships.
    private bool _supplements;

    private readonly TaxOptions _tax = new()
    {
        DefaultCategory = "standard",
        Rates = { ["standard"] = 0.2m, ["reduced"] = 0.05m }
    };

    [Fact]
    public async Task A_confirmed_order_is_amended_at_the_handlers_clock()
    {
        Order order = Confirmed();

        Result result = await Amend(order, Guid.CreateVersion7(), 1.9m);

        result.IsSuccess.ShouldBeTrue();
        order.Lines[0].Quantity.ShouldBe(1.9m);
        order.DomainEvents.OfType<OrderAmendedDomainEvent>().ShouldHaveSingleItem().OccurredAt.ShouldBe(Now);
    }

    [Theory]
    [InlineData("standard", false)]
    [InlineData("exempt", true)]
    public async Task A_taxed_product_is_not_added_to_an_order_whose_prices_were_on_the_other_basis(
        string category,
        bool succeeds)
    {
        var pears = ProductId.New();
        _prices[pears] = new PricedProduct(Money.Of(1m, "EUR"), "KGM", 0.1m, 0m, "Pears", category);
        Order order = Confirmed(held: 100m);
        _tax.PricesIncludeTax = false;
        _tax.Rates["exempt"] = 0m;

        Result result = await Add(order, new AddedProduct(pears.Value, 1m));

        result.IsSuccess.ShouldBe(succeeds, "a price that bears no tax is the same on both");
        order.Lines.Count.ShouldBe(succeeds ? 2 : 1);
    }

    [Fact]
    public async Task A_repeat_after_the_packing_succeeds_and_changes_nothing()
    {
        Order order = Confirmed();
        Guid amendment = Guid.CreateVersion7();
        await Amend(order, amendment, 1.9m);
        order.MarkPacked(Now);

        Result result = await Amend(order, amendment, 1.9m);

        result.IsSuccess.ShouldBeTrue("the order already applied it, so the redelivery is no fault");
        order.DomainEvents.OfType<OrderAmendedDomainEvent>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Amending_an_unconfirmed_order_is_retryable()
    {
        Order order = Placed();
        order.ConfirmStock(Now);

        Result result = await Amend(order, Guid.CreateVersion7(), 1.9m);

        result.Error.ShouldBe(OrderErrors.NotConfirmed);
        result.Error.Type.ShouldBe(ErrorType.Unavailable, "the confirmation is in flight, which time fixes");
    }

    [Fact]
    public async Task Amending_a_packed_order_is_a_rejection()
    {
        Order order = Confirmed();
        order.MarkPacked(Now);

        Result result = await Amend(order, Guid.CreateVersion7(), 1.9m);

        result.Error.ShouldBe(OrderErrors.NotAmendable);
        result.Error.Type.ShouldBe(ErrorType.Rule);
    }

    [Fact]
    public async Task An_amendment_breaking_a_rule_of_the_order_is_a_rejection()
    {
        Order order = Confirmed();

        Result result = await Amend(order, Guid.CreateVersion7(), 2.5m);

        result.Error.ShouldBe(
            OrderErrors.AmendmentRefused("An amended total is at most the amount held."),
            "2.5 kg is 10.00, 8.80 is held, and the customer is not asked for what no payment covers");
        result.Error.Type.ShouldBe(ErrorType.Rule);
        order.Status.ShouldBe(OrderStatus.Confirmed);
    }

    [Fact]
    public async Task Amending_an_order_that_does_not_exist_is_not_found()
    {
        Result result = await Handler().HandleAsync(
            new AmendOrderCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), [], CommandOrigin.System),
            TestContext.Current.CancellationToken);

        result.Error.ShouldBe(OrderErrors.NotFound);
    }

    [Fact]
    public async Task A_replacement_takes_the_price_and_the_unit_this_service_holds()
    {
        Order order = Confirmed();
        Guid pears = Priced(3.90m, "KGM", step: 0.1m, tolerance: 0.5m);

        Result result = await Add(order, new AddedProduct(pears, 1.8m, order.Lines[0].Id.Value));

        result.IsSuccess.ShouldBeTrue();
        OrderLine added = order.Lines[1];
        added.ProductId.Value.ShouldBe(pears);
        added.Unit.ShouldBe("KGM");
        added.UnitPrice.ShouldBe(Money.Of(3.90m, "EUR"));
        added.UpperBound.ShouldBe(1.8m, "the product's tolerance is for a quantity not weighed yet");
        added.Replaces.ShouldBe(order.Lines[0].Id);
        order.Lines[0].Quantity.ShouldBe(0m);
    }

    [Fact]
    public async Task An_addition_no_order_could_be_placed_for_is_a_rejection_with_the_placements_code()
    {
        Order order = Confirmed();
        Guid pears = Priced(3.90m, "KGM", step: 0.1m);
        Guid saffron = Priced(0.01m, "KGM", step: 0.1m);

        Guid unpriced = Guid.CreateVersion7();

        Error unavailable = (await Add(order, new AddedProduct(unpriced, 1m))).Error;
        unavailable.Code.ShouldBe("order.products_unavailable");
        unavailable.Description.ShouldContain(unpriced.ToString());
        Error offStep = (await Add(order, new AddedProduct(pears, 0.05m))).Error;
        offStep.Code.ShouldBe("order.quantity_off_step");
        offStep.Description.ShouldContain(pears.ToString());
        Error costless = (await Add(order, new AddedProduct(saffron, 0.1m))).Error;
        costless.Code.ShouldBe("order.quantity_below_minor_unit");
        costless.Description.ShouldContain(saffron.ToString());

        order.Lines.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_product_added_twice_is_named_once_by_the_refusal()
    {
        Order order = Confirmed();
        Guid pears = Priced(3.90m, "KGM", step: 0.1m);
        Guid saffron = Priced(0.01m, "KGM", step: 0.1m);

        Error offStep = (await Add(order, new AddedProduct(pears, 0.05m), new AddedProduct(pears, 0.05m))).Error;
        Error costless = (await Add(order, new AddedProduct(saffron, 0.1m), new AddedProduct(saffron, 0.1m))).Error;

        offStep.Description.ShouldEndWith($"step: {pears}.");
        costless.Description.ShouldBe($"1 product(s) ordered in a quantity too small to cost anything: {saffron}.");
    }

    [Fact]
    public async Task An_order_is_amended_within_the_bounds_it_could_be_placed_in()
    {
        Order order = Confirmed();
        Guid free = Priced(0m, UnitsOfMeasure.Piece, step: 1m);
        AddedProduct[] full =
        [
            .. Enumerable.Range(0, OrderLimits.MaxLines)
                .Select(_ => new AddedProduct(Priced(0m, UnitsOfMeasure.Piece, step: 1m), 1m))
        ];

        (await Add(order, new AddedProduct(free, OrderLimits.MaxQuantity + 1)))
            .Error.Code.ShouldBe("order.amendment_refused");
        (await Add(order, full)).Error.Code.ShouldBe("order.amendment_refused", "the line it has makes one too many");

        (await Add(order, full[1..])).IsSuccess.ShouldBeTrue();
        order.Lines.Count.ShouldBe(OrderLimits.MaxLines);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task An_addition_of_no_positive_quantity_is_a_rejection(int quantity)
    {
        Order order = Confirmed(SubstitutionPolicy.Allow);

        Result result = await Add(order, new AddedProduct(Priced(1m, UnitsOfMeasure.Piece, step: 1m), quantity));

        result.Error.ShouldBe(OrderErrors.AmendmentRefused("Quantity must be positive."));
    }

    [Fact]
    public async Task An_addition_the_customer_refused_is_a_rejection()
    {
        Order order = Confirmed(SubstitutionPolicy.Refuse);

        Result result = await Add(order, new AddedProduct(Priced(1m, UnitsOfMeasure.Piece, step: 1m), 1m));

        result.Error.ShouldBe(OrderErrors.AmendmentRefused("The customer takes nothing they did not order."));
        order.Proposals.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_addition_the_customer_is_asked_about_is_proposed_for_the_configured_time()
    {
        Order order = Confirmed(SubstitutionPolicy.Ask);
        Guid pears = Priced(3.90m, "KGM", step: 0.1m);

        Result result = await Add(order, new AddedProduct(pears, 1.8m, order.Lines[0].Id.Value));

        result.IsSuccess.ShouldBeTrue();
        order.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(2m);
        AmendmentProposal proposal = order.OpenProposal.ShouldNotBeNull();
        proposal.ExpiresAt.ShouldBe(Now.AddMinutes(7));
        proposal.Lines[^1].ProductId.Value.ShouldBe(pears);
        proposal.Lines[^1].UnitPrice.ShouldBe(3.90m);
    }

    [Fact]
    public async Task An_amendment_while_the_customer_is_asked_is_a_rejection_and_the_first_ones_repeat_is_not()
    {
        Order order = Confirmed(SubstitutionPolicy.Ask);
        Guid amendment = Guid.CreateVersion7();
        AddedProduct pears = new(Priced(3.90m, "KGM", step: 0.1m), 1.8m, order.Lines[0].Id.Value);
        await Add(order, amendment, pears);

        (await Amend(order, Guid.CreateVersion7(), 1.9m)).Error.ShouldBe(OrderErrors.ProposalOpen);
        (await Add(order, amendment, pears)).IsSuccess.ShouldBeTrue();

        OrderErrors.ProposalOpen.Type.ShouldBe(ErrorType.Rule, "a retry within seconds would find it still open");
        order.Proposals.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_line_past_its_bound_is_proposed_up_to_what_an_order_takes_of_one_product()
    {
        Order order = Confirmed(held: 1_000_000m);

        (await Amend(order, Guid.CreateVersion7(), OrderLimits.MaxQuantity + 1))
            .Error.Code.ShouldBe("order.amendment_refused");
        order.Proposals.ShouldBeEmpty();

        (await Amend(order, Guid.CreateVersion7(), OrderLimits.MaxQuantity)).IsSuccess.ShouldBeTrue();
        order.OpenProposal.ShouldNotBeNull();
    }

    [Fact]
    public void A_null_product_and_one_with_no_quantity_are_refused_by_the_validator()
    {
        AmendOrderValidator validator = new();
        AmendOrderCommand With(params AddedProduct[]? added) =>
            new(Guid.CreateVersion7(), Guid.CreateVersion7(), [], CommandOrigin.User, added);

        validator.Validate(With(null)).IsValid.ShouldBeTrue("an amendment need not add anything");
        validator.Validate(With(new AddedProduct(Guid.CreateVersion7(), 1m))).IsValid.ShouldBeTrue();
        validator.Validate(With(new AddedProduct(Guid.CreateVersion7(), null))).IsValid.ShouldBeFalse();
        validator.Validate(With([null!])).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void More_lines_or_products_than_an_order_holds_are_one_failure_whatever_they_are()
    {
        AmendOrderValidator validator = new();
        AmendOrderCommand nothing = new(Guid.CreateVersion7(), Guid.CreateVersion7(), [], CommandOrigin.User);
        AmendedQuantity[] lines =
            [null!, .. Enumerable.Repeat(new AmendedQuantity(Guid.Empty, null), OrderLimits.MaxLines)];
        AddedProduct[] added = [null!, .. Enumerable.Repeat(new AddedProduct(Guid.Empty, null), OrderLimits.MaxLines)];

        validator.Validate(nothing with { Lines = lines })
            .Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(AmendOrderCommand.Lines));
        validator.Validate(nothing with { Added = added })
            .Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(AmendOrderCommand.Added));

        AmendedQuantity[] full =
            [.. Enumerable.Repeat(new AmendedQuantity(Guid.CreateVersion7(), 1m), OrderLimits.MaxLines)];
        validator.Validate(nothing with { Lines = full }).IsValid.ShouldBeTrue();
    }

    [Fact]
    public async Task An_added_product_takes_its_name_and_the_rate_the_table_has_now()
    {
        Order order = Confirmed();
        ProductId candle = new(Priced(0.50m, UnitsOfMeasure.Piece, 1m));
        _prices[candle] = _prices[candle] with { Name = "Candle", TaxCategory = "reduced" };

        (await Add(order, new AddedProduct(candle.Value, 1m))).IsSuccess.ShouldBeTrue();

        order.Lines[^1].ProductName.ShouldBe("Candle");
        order.Lines[^1].Tax.ShouldBe(TaxRate.Of("reduced", 0.05m));
    }

    // Three kilograms come to 12.00, and 8.80 is held.
    [Fact]
    public async Task Above_the_amount_held_is_refused_until_supplements_are_switched_on_and_then_proposed()
    {
        Order order = Confirmed();

        (await Amend(order, Guid.CreateVersion7(), 3m)).Error.Code.ShouldBe(OrderErrors.AmendmentRefused("").Code);
        order.Proposals.ShouldBeEmpty();

        _supplements = true;
        (await Amend(order, Guid.CreateVersion7(), 3m)).IsSuccess.ShouldBeTrue();
        order.OpenProposal.ShouldNotBeNull().Total.ShouldBe(12m);
        order.Revision.ShouldBe(0);
    }

    [Fact]
    public async Task A_total_this_service_cannot_record_is_refused_though_the_customer_could_be_asked()
    {
        _supplements = true;
        Order order = Confirmed();
        Guid dear = Priced(OrderAmounts.Ceiling - 1m, UnitsOfMeasure.Piece, 1m);

        (await Add(order, new AddedProduct(dear, 1m))).Error.ShouldBe(OrderErrors.TotalBeyondCeiling);
    }

    private Task<Result> Add(Order order, params AddedProduct[] added) =>
        Add(order, Guid.CreateVersion7(), added);

    private Task<Result> Add(Order order, Guid amendment, params AddedProduct[] added) =>
        Handler().HandleAsync(
            new AmendOrderCommand(order.Id.Value, amendment, [], CommandOrigin.System, added),
            TestContext.Current.CancellationToken);

    private Guid Priced(decimal amount, string unit, decimal step, decimal tolerance = 0m)
    {
        ProductId product = ProductId.New();
        _prices[product] = new PricedProduct(Money.Of(amount, "EUR"), unit, step, tolerance);
        return product.Value;
    }

    private Task<Result> Amend(Order order, Guid amendment, decimal quantity) =>
        Handler().HandleAsync(
            new AmendOrderCommand(
                order.Id.Value,
                amendment,
                [new AmendedQuantity(order.Lines[0].Id.Value, quantity)],
                CommandOrigin.System),
            TestContext.Current.CancellationToken);

    // Off the queue there is no principal, and no claim is asked for (ADR-330).
    private AmendOrderHandler Handler() =>
        new(
            new Orders(_orders),
            new Prices(_prices),
            TestUser.Nobody,
            new FixedClock(Now),
            new OrderFulfilmentOptions(),
            new OrderAmendmentOptions
            {
                ConsentTimeout = TimeSpan.FromMinutes(7),
                SupplementaryPayments = _supplements
            },
            _tax);

    // Two kilograms at 4.00, bound 2.2 by a tenth's tolerance.
    private Order Placed(SubstitutionPolicy substitution = SubstitutionPolicy.Allow)
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0.1m)],
            "EUR",
            [],
            Now,
            substitution);
        _orders[order.Id] = order;
        return order;
    }

    private Order Confirmed(SubstitutionPolicy substitution = SubstitutionPolicy.Allow, decimal? held = null)
    {
        Order order = Placed(substitution);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("psp-1"), Now, held);
        return order;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Prices(Dictionary<ProductId, PricedProduct> prices) : IProductPriceReader
    {
        public Task<IReadOnlyDictionary<ProductId, PricedProduct>> GetAsync(
            IReadOnlyCollection<ProductId> productIds,
            string currency,
            CancellationToken ct)
        {
            currency.ShouldBe("EUR", "a price in another currency than the order's is no price for it");

            return Task.FromResult<IReadOnlyDictionary<ProductId, PricedProduct>>(
                prices.Where(p => productIds.Contains(p.Key)).ToDictionary());
        }
    }

    private sealed class Orders(Dictionary<OrderId, Order> orders) : IOrderRepository
    {
        public Task<Order?> GetAsync(OrderId id, CancellationToken ct) =>
            Task.FromResult(orders.GetValueOrDefault(id));

        public void Add(Order order) => orders[order.Id] = order;
    }
}

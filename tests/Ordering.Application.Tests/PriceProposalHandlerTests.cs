using Common.Application;
using Common.Domain;
using Ordering.Application.Orders;
using Ordering.Application.Orders.AnswerPriceProposal;
using Ordering.Application.Orders.CheckHeldPrices;
using Ordering.Application.Orders.ExpirePriceWait;
using Ordering.Application.Orders.RepriceOrder;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>What the three commands compare an unpaid order with, and who may answer the price it is asked about.
/// </summary>
public class PriceProposalHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    private static readonly Guid Buyer = Guid.CreateVersion7();

    private static readonly ProductId Lamp = ProductId.New();

    private readonly StatedPriceHold _hold = new()
    {
        Current = PriceHoldRules.Off with { Enabled = true, ConsentTimeout = TimeSpan.FromMinutes(12) }
    };

    private readonly TaxOptions _tax = new() { PricesIncludeTax = true };

    private readonly Clock _clock = new();

    private readonly OneOrder _orders = new();

    private readonly Prices _prices = new();

    [Theory]
    [InlineData(100.00, false)]
    [InlineData(100.01, true)]
    [InlineData(99.99, true)]
    [InlineData(null, false)]
    public async Task A_check_compares_with_the_current_price_and_a_product_without_one_has_not_moved(
        double? current,
        bool moved)
    {
        Unpaid(current);

        (await Check()).IsSuccess.ShouldBeTrue();

        _orders.Order.DomainEvents.OfType<OrderPricesMovedDomainEvent>().Count().ShouldBe(moved ? 1 : 0);
        _orders.Order.DomainEvents.OfType<OrderPriceHoldExtendedDomainEvent>().Count().ShouldBe(moved ? 0 : 1);
    }

    [Fact]
    public async Task A_lower_price_is_taken_and_a_higher_one_waits_for_the_deployments_own_time()
    {
        Unpaid(80);
        (await Reprice()).IsSuccess.ShouldBeTrue();
        _orders.Order.Total.ShouldBe(Money.Of(80m, "EUR"));
        _orders.Order.PaymentAttempt.ShouldBe(2);

        PriceProposal proposal = await ProposedAsync();
        proposal.ExpiresAt.ShouldBe(Now.AddMinutes(12), "the operator's and not the default");
        _orders.Order.Total.ShouldBe(Money.Of(100m, "EUR"));
    }

    [Fact]
    public async Task Prices_under_another_tax_rule_than_the_orders_are_not_compared()
    {
        Unpaid(120);
        _tax.PricesIncludeTax = false;

        await Reprice();

        _orders.Order.OpenPriceProposal.ShouldBeNull();
        _orders.Order.Total.ShouldBe(Money.Of(100m, "EUR"));
    }

    [Fact]
    public async Task A_total_this_service_cannot_record_is_never_put_to_the_customer()
    {
        Unpaid((double)OrderAmounts.Ceiling);

        await Reprice();

        _orders.Order.Status.ShouldBe(OrderStatus.Cancelled);
        _orders.Order.PriceProposals.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, ProposalState.Accepted)]
    [InlineData(false, ProposalState.Declined)]
    public async Task The_customers_answer_closes_it_once_and_the_same_answer_again_succeeds(
        bool accept,
        ProposalState state)
    {
        PriceProposal proposal = await ProposedAsync();

        (await Answer(proposal, accept)).IsSuccess.ShouldBeTrue();
        (await Answer(proposal, accept)).IsSuccess.ShouldBeTrue("the client's retry lost only the response");
        (await Answer(proposal, !accept)).Error.ShouldBe(OrderErrors.ProposalClosed);

        proposal.State.ShouldBe(state);
    }

    [Fact]
    public async Task Nobody_but_the_orders_customer_may_answer()
    {
        PriceProposal proposal = await ProposedAsync();

        foreach (ICurrentUser caller in new[] { new TestUser(Guid.CreateVersion7()), TestUser.Nobody })
            (await Answer(proposal, accept: true, caller)).Error.ShouldBe(OrderErrors.NotFound);

        proposal.State.ShouldBe(ProposalState.Open);
    }

    [Fact]
    public async Task An_answer_past_the_deadline_is_a_rejection_though_the_wait_has_not_ended()
    {
        PriceProposal proposal = await ProposedAsync();
        _clock.Now = proposal.ExpiresAt;

        (await Answer(proposal, accept: true)).Error.ShouldBe(OrderErrors.ProposalClosed);
        (await Answer(proposal, accept: false)).Error.ShouldBe(OrderErrors.ProposalClosed);
    }

    [Fact]
    public async Task An_answer_to_a_proposal_the_order_never_had_is_not_found()
    {
        await ProposedAsync();

        Result result = await new AnswerPriceProposalHandler(_orders, new TestUser(Buyer), _clock).HandleAsync(
            new AnswerPriceProposalCommand(_orders.Order.Id.Value, Guid.CreateVersion7(), Accept: true),
            TestContext.Current.CancellationToken);

        result.Error.ShouldBe(OrderErrors.ProposalNotFound);
    }

    [Fact]
    public async Task The_end_of_the_wait_cancels_an_unanswered_order_and_leaves_one_that_went_on()
    {
        await ProposedAsync();
        (await Expire()).IsSuccess.ShouldBeTrue();
        _orders.Order.Status.ShouldBe(OrderStatus.Cancelled);

        PriceProposal answered = await ProposedAsync();
        await Answer(answered, accept: true);
        (await Expire()).IsSuccess.ShouldBeTrue("a late one is no fault");
        _orders.Order.Status.ShouldBe(OrderStatus.AwaitingPayment);
    }

    [Fact]
    public async Task A_command_for_an_order_this_service_lacks_is_not_found()
    {
        Unpaid(100);
        Guid order = _orders.Order.Id.Value;
        _orders.Order = Placed();

        (await Check(order)).Error.ShouldBe(OrderErrors.NotFound);
        (await Reprice(order)).Error.ShouldBe(OrderErrors.NotFound);
        (await Expire(order)).Error.ShouldBe(OrderErrors.NotFound);
    }

    private Task<Result> Check(Guid? order = null) =>
        new CheckHeldPricesHandler(_orders, _prices, _tax, _clock).HandleAsync(
            new CheckHeldPricesCommand(order ?? _orders.Order.Id.Value, 1),
            TestContext.Current.CancellationToken);

    private Task<Result> Reprice(Guid? order = null) =>
        new RepriceOrderHandler(_orders, _prices, _tax, _hold, _clock).HandleAsync(
            new RepriceOrderCommand(order ?? _orders.Order.Id.Value, 2),
            TestContext.Current.CancellationToken);

    private Task<Result> Expire(Guid? order = null) =>
        new ExpirePriceWaitHandler(_orders, _clock).HandleAsync(
            new ExpirePriceWaitCommand(order ?? _orders.Order.Id.Value, 1),
            TestContext.Current.CancellationToken);

    private Task<Result> Answer(PriceProposal proposal, bool accept, ICurrentUser? caller = null) =>
        new AnswerPriceProposalHandler(_orders, caller ?? new TestUser(Buyer), _clock).HandleAsync(
            new AnswerPriceProposalCommand(_orders.Order.Id.Value, proposal.Id.Value, accept),
            TestContext.Current.CancellationToken);

    private async Task<PriceProposal> ProposedAsync()
    {
        Unpaid(120);
        await Reprice();

        return _orders.Order.OpenPriceProposal.ShouldNotBeNull();
    }

    private void Unpaid(double? current)
    {
        _clock.Now = Now;
        _orders.Order = Placed();
        _prices.Lamp = (decimal?)current;
    }

    // One lamp at 100.00, whose hold ends now.
    private Order Placed()
    {
        DateTimeOffset placed = Now.AddMinutes(-15);
        Order order = Order.Place(
            new CustomerId(Buyer),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(Lamp, UnitsOfMeasure.Piece, 1m, Money.Of(100m, "EUR"), 0m)],
            "EUR",
            [],
            placed,
            hold: _hold.Current);
        order.ConfirmStock(placed);
        order.ClearDomainEvents();

        return order;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = PriceProposalHandlerTests.Now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Prices : IProductPriceReader
    {
        public decimal? Lamp { get; set; }

        public Task<IReadOnlyDictionary<ProductId, PricedProduct>> GetAsync(
            IReadOnlyCollection<ProductId> productIds,
            string currency,
            CancellationToken ct)
        {
            Dictionary<ProductId, PricedProduct> prices = [];
            if (Lamp is { } amount)
            {
                prices[productIds.ShouldHaveSingleItem()] =
                    new(Money.Of(amount, currency), UnitsOfMeasure.Piece, 1m, 0m);
            }

            return Task.FromResult<IReadOnlyDictionary<ProductId, PricedProduct>>(prices);
        }
    }

    private sealed class OneOrder : IOrderRepository
    {
        public Order Order { get; set; } = null!;

        public Task<Order?> GetAsync(OrderId id, CancellationToken ct) =>
            Task.FromResult(id == Order.Id ? Order : null);

        public void Add(Order order) => Order = order;
    }
}

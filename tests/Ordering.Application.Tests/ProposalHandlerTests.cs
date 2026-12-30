using Common.Application;
using Common.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Ordering.Application.Orders;
using Ordering.Application.Orders.AnswerProposal;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Application.Orders.ExpireProposal;
using Ordering.Application.Orders.MarkOrderPacked;
using Ordering.Application.Orders.MarkOrderShipped;
using Ordering.Application.Orders.Packing.WithdrawProposal;
using Ordering.Application.Orders.SettleSupplement;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>Who may end a proposal, and what a repeat of each answer finds (ADR-335).</summary>
public class ProposalHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private static readonly Guid Buyer = Guid.CreateVersion7();

    private static readonly Guid Packer = Guid.CreateVersion7();

    private readonly OneOrder _orders = new();

    private readonly Clock _clock = new();

    private readonly OrderAmendmentOptions _amendment = new() { ConsentTimeout = TimeSpan.FromMinutes(7) };

    [Theory]
    [InlineData(true, ProposalState.Accepted)]
    [InlineData(false, ProposalState.Declined)]
    public async Task The_customers_answer_closes_it_once_and_the_same_answer_again_succeeds(
        bool accept,
        ProposalState state)
    {
        AmendmentProposal proposal = Proposed();

        (await Answer(proposal, accept)).IsSuccess.ShouldBeTrue();
        (await Answer(proposal, accept)).IsSuccess.ShouldBeTrue("the client's retry lost only the response");
        (await Answer(proposal, !accept)).Error.ShouldBe(OrderErrors.ProposalClosed);

        proposal.State.ShouldBe(state);
        _orders.Order.Revision.ShouldBe(accept ? 1 : 0);
    }

    [Fact]
    public async Task Nobody_but_the_orders_customer_may_answer()
    {
        AmendmentProposal proposal = Proposed();

        foreach (ICurrentUser caller in new ICurrentUser[] { new TestUser(Packer), TestUser.Nobody, new Admin() })
            (await Answer(proposal, accept: true, caller)).Error.ShouldBe(OrderErrors.NotFound);

        proposal.State.ShouldBe(ProposalState.Open);
    }

    [Fact]
    public async Task An_acceptance_past_the_deadline_is_a_rejection_though_the_timer_is_late()
    {
        AmendmentProposal proposal = Proposed();
        _clock.Now = proposal.ExpiresAt;

        (await Answer(proposal, accept: true)).Error.ShouldBe(OrderErrors.ProposalClosed);

        _orders.Order.Revision.ShouldBe(0);
    }

    [Fact]
    public async Task An_answer_to_a_proposal_the_order_never_had_is_not_found()
    {
        Proposed();

        Result result = await new AnswerProposalHandler(_orders, new TestUser(Buyer), _clock, _amendment).HandleAsync(
            new AnswerProposalCommand(_orders.Order.Id.Value, Guid.CreateVersion7(), Accept: false),
            TestContext.Current.CancellationToken);

        result.Error.ShouldBe(OrderErrors.ProposalNotFound);
    }

    [Fact]
    public async Task A_packer_withdraws_under_the_claim_and_the_repeat_needs_none()
    {
        AmendmentProposal proposal = Proposed();

        (await Withdraw(proposal)).Error.ShouldBe(OrderErrors.NotClaimed);
        _orders.Order.StartPacking(new PackerId(Packer), Now, TimeSpan.FromMinutes(30));
        (await Withdraw(proposal)).IsSuccess.ShouldBeTrue();
        _orders.Order.ReleasePacking();
        (await Withdraw(proposal)).IsSuccess.ShouldBeTrue("the first may have been the claim's last act");

        proposal.State.ShouldBe(ProposalState.Withdrawn);
    }

    [Fact]
    public async Task A_withdrawal_of_one_the_customer_answered_is_a_rejection()
    {
        AmendmentProposal proposal = Proposed();
        _orders.Order.StartPacking(new PackerId(Packer), Now, TimeSpan.FromMinutes(30));
        await Answer(proposal, accept: true);

        (await Withdraw(proposal)).Error.ShouldBe(OrderErrors.ProposalClosed);
    }

    [Fact]
    public async Task The_timer_closes_an_open_one_and_leaves_an_answered_one()
    {
        AmendmentProposal open = Proposed();
        (await Expire(open)).IsSuccess.ShouldBeTrue();
        open.State.ShouldBe(ProposalState.Expired);

        AmendmentProposal answered = Proposed();
        await Answer(answered, accept: true);
        (await Expire(answered)).IsSuccess.ShouldBeTrue("a redelivered or late timer is no fault");
        answered.State.ShouldBe(ProposalState.Accepted);
    }

    [Fact]
    public void Every_state_has_a_code_of_its_own() =>
        Enum.GetValues<ProposalState>().Select(ProposalStates.ToCode).ShouldBeUnique();

    [Fact]
    public async Task The_packing_waits_for_the_answer_and_a_despatch_does_not()
    {
        AmendmentProposal proposal = Proposed();
        Guid order = _orders.Order.Id.Value;

        Result packed = await new MarkOrderPackedHandler(
            _orders,
            TestUser.Nobody,
            _clock,
            new OrderFulfilmentOptions()).HandleAsync(
                new MarkOrderPackedCommand(order, CommandOrigin.System),
                TestContext.Current.CancellationToken);
        packed.Error.ShouldBe(OrderErrors.ProposalOpen);

        Result shipped = await Shipping().HandleAsync(
            new MarkOrderShippedCommand(order, TrackingNumber.Of("TRK-1")),
            TestContext.Current.CancellationToken);

        shipped.IsSuccess.ShouldBeTrue("the parcel has left, so there is nothing more to ask");
        proposal.State.ShouldBe(ProposalState.Withdrawn);
        _orders.Order.Status.ShouldBe(OrderStatus.Shipped);
        _orders.Order.DomainEvents.OfType<OrderPackedDomainEvent>().ShouldHaveSingleItem().Revision.ShouldBe(0);
    }

    [Fact]
    public async Task An_acceptance_above_the_amount_held_waits_as_long_for_its_payment_as_for_the_answer()
    {
        AmendmentProposal proposal = Proposed(loaves: 3m);

        (await Answer(proposal, accept: true)).IsSuccess.ShouldBeTrue();
        (await Answer(proposal, accept: true)).IsSuccess.ShouldBeTrue("the answer was given, paid for or not");
        (await Answer(proposal, accept: false)).Error.ShouldBe(OrderErrors.ProposalClosed);

        proposal.State.ShouldBe(ProposalState.AwaitingPayment);
        proposal.PaymentExpiresAt.ShouldBe(Now.AddMinutes(7), "the deployment's own time and not the default");
        _orders.Order.Revision.ShouldBe(0);
    }

    [Theory]
    [InlineData(true, ProposalState.Accepted, 1)]
    [InlineData(false, ProposalState.Unpaid, 0)]
    public async Task Payments_verdict_applies_the_amendment_or_closes_it_and_the_second_changes_nothing(
        bool paid,
        ProposalState state,
        int revision)
    {
        AmendmentProposal proposal = Proposed(loaves: 3m);
        await Answer(proposal, accept: true);

        (await Settle(paid)).IsSuccess.ShouldBeTrue();
        (await Settle(!paid)).IsSuccess.ShouldBeTrue();

        proposal.State.ShouldBe(state);
        _orders.Order.Revision.ShouldBe(revision);
    }

    [Fact]
    public async Task A_verdict_on_an_order_this_service_lacks_is_not_found()
    {
        Proposed();

        Result result = await new SettleSupplementHandler(_orders, _clock).HandleAsync(
            new SettleSupplementCommand(Guid.CreateVersion7(), 1, Paid: true),
            TestContext.Current.CancellationToken);

        result.Error.ShouldBe(OrderErrors.NotFound);
    }

    [Fact]
    public async Task The_answers_timer_leaves_one_that_waits_for_its_payment_and_the_payments_timer_closes_it()
    {
        AmendmentProposal proposal = Proposed(loaves: 3m);
        await Answer(proposal, accept: true);

        await Expire(proposal);
        proposal.State.ShouldBe(ProposalState.AwaitingPayment, "that timer was armed when it was proposed");

        await Expire(proposal, supplement: 1);
        proposal.State.ShouldBe(ProposalState.Unpaid);
    }

    [Fact]
    public async Task A_despatch_withdraws_one_that_waits_for_its_payment_and_a_packing_is_refused()
    {
        AmendmentProposal proposal = Proposed(loaves: 3m);
        await Answer(proposal, accept: true);
        Guid order = _orders.Order.Id.Value;

        (await new MarkOrderPackedHandler(_orders, TestUser.Nobody, _clock, new OrderFulfilmentOptions()).HandleAsync(
                new MarkOrderPackedCommand(order, CommandOrigin.System),
                TestContext.Current.CancellationToken))
            .Error.ShouldBe(OrderErrors.ProposalOpen);
        (await Shipping().HandleAsync(
                new MarkOrderShippedCommand(order, TrackingNumber.Of("TRK-1")),
                TestContext.Current.CancellationToken))
            .IsSuccess.ShouldBeTrue();

        proposal.State.ShouldBe(ProposalState.Withdrawn);
        _orders.Order.DomainEvents.OfType<OrderAmendmentClosedDomainEvent>().ShouldHaveSingleItem()
            .SupplementSequence.ShouldBe(1, "Payments gives back what it may have taken by now");
    }

    private MarkOrderShippedHandler Shipping() =>
        new(_orders, new UnusedUnitOfWork(), _clock, NullLogger<MarkOrderShippedHandler>.Instance);

    private Task<Result> Settle(bool paid) =>
        new SettleSupplementHandler(_orders, _clock).HandleAsync(
            new SettleSupplementCommand(_orders.Order.Id.Value, 1, paid),
            TestContext.Current.CancellationToken);

    private Task<Result> Answer(AmendmentProposal proposal, bool accept, ICurrentUser? caller = null) =>
        new AnswerProposalHandler(_orders, caller ?? new TestUser(Buyer), _clock, _amendment).HandleAsync(
            new AnswerProposalCommand(_orders.Order.Id.Value, proposal.Id.Value, accept),
            TestContext.Current.CancellationToken);

    private Task<Result> Withdraw(AmendmentProposal proposal) =>
        new WithdrawProposalHandler(_orders, new TestUser(Packer), _clock, new OrderFulfilmentOptions()).HandleAsync(
            new WithdrawProposalCommand(_orders.Order.Id.Value, proposal.Id.Value),
            TestContext.Current.CancellationToken);

    private Task<Result> Expire(AmendmentProposal proposal, int? supplement = null) =>
        new ExpireProposalHandler(_orders, _clock).HandleAsync(
            new ExpireProposalCommand(_orders.Order.Id.Value, proposal.Id.Value, supplement),
            TestContext.Current.CancellationToken);

    // Two loaves at 2.50, and another bread at 2.40 in place of them that the customer is asked about; three of it
    // are 2.20 above the 5.00 held.
    private AmendmentProposal Proposed(decimal loaves = 1m)
    {
        Order order = Order.Place(
            new CustomerId(Buyer),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 2m, Money.Of(2.50m, "EUR"), 0m)],
            "EUR",
            [],
            Now,
            SubstitutionPolicy.Ask);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("psp-1"), Now);
        order.Propose(
            Guid.CreateVersion7(),
            [],
            Now,
            TimeSpan.FromMinutes(5),
            [new(ProductId.New(), UnitsOfMeasure.Piece, loaves, Money.Of(2.40m, "EUR"), order.Lines[0].Id)],
            mayExceedHeld: true);
        _orders.Order = order;

        return order.OpenProposal!;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = ProposalHandlerTests.Now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Admin : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public Guid Id => Packer;

        public bool TryGetId(out Guid id)
        {
            id = Packer;
            return true;
        }

        public bool HasPermission(string permission) => true;
    }

    private sealed class OneOrder : IOrderRepository
    {
        public Order Order { get; set; } = null!;

        public Task<Order?> GetAsync(OrderId id, CancellationToken ct) =>
            Task.FromResult(id == Order.Id ? Order : null);

        public void Add(Order order) => Order = order;
    }
}

using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>What becomes of an unpaid order whose prices are held to a time: they are held for longer, taken as they
/// are now, or put to its customer.</summary>
public class OrderPriceHoldTests
{
    private const decimal Ceiling = 1000m;

    private static readonly DateTimeOffset Placed = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan Consent = TimeSpan.FromMinutes(10);

    private static readonly DateTimeOffset Limit = Placed.AddMinutes(60);

    // When the prices' time is up.
    private static readonly DateTimeOffset Now = Placed + Window;

    private static readonly ProductId Lamp = ProductId.New();

    private static Money Eur(decimal amount) => Money.Of(amount, "EUR");

    /// <summary>A lamp at 100.00 with nothing else, unpaid.</summary>
    private static Order AnUnpaidOrder(bool held = true, decimal discount = 0m)
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(Lamp, UnitsOfMeasure.Piece, 1m, Eur(100m), 0m, "Lamp")],
            "EUR",
            [],
            Placed,
            discounts: discount > 0 ? [new("promotion", Eur(discount), Lamp)] : null,
            hold: PriceHoldRules.Off with { Enabled = held });
        order.ConfirmStock(Placed);
        order.ClearDomainEvents();
        return order;
    }

    private static PriceComparison At(Order order, decimal lamp) =>
        order.Compare(
            new Dictionary<ProductId, CurrentPrice> { [Lamp] = new(lamp, UnitsOfMeasure.Piece) },
            pricesIncludeTax: true);

    private static void Check(Order order, decimal lamp, DateTimeOffset? now = null, int attempt = 1) =>
        order.CheckHeldPrices(attempt, At(order, lamp), now ?? Now);

    private static void Reprice(Order order, decimal lamp, DateTimeOffset? now = null, int attempt = 2) =>
        order.Reprice(attempt, At(order, lamp), Consent, Ceiling, now ?? Now);

    private static PriceProposal Proposed(Order order, decimal lamp = 120m, DateTimeOffset? now = null)
    {
        Reprice(order, lamp, now);
        PriceProposal proposal = order.OpenPriceProposal.ShouldNotBeNull();
        order.ClearDomainEvents();
        return proposal;
    }

    private static void ShouldBeCancelled(Order order, CancellationReason reason)
    {
        order.Status.ShouldBe(OrderStatus.Cancelled);
        OrderCancelledDomainEvent cancelled = order.DomainEvents.OfType<OrderCancelledDomainEvent>()
            .ShouldHaveSingleItem();
        cancelled.Reason.ShouldBe(reason);
        cancelled.Origin.ShouldBe(CancellationOrigin.Workflow, "nobody asked for it, so the saga must not fault");
    }

    [Fact]
    public void The_same_prices_are_held_for_the_window_again()
    {
        Order order = AnUnpaidOrder();

        Check(order, 100m);

        order.PriceHeldUntil.ShouldBe(Now + Window);
        order.PaymentAttempt.ShouldBe(1);
        order.DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new OrderPriceHoldExtendedDomainEvent(order.Id, 1, Now + Window, Now));
    }

    [Fact]
    public void They_are_held_to_no_later_than_the_orders_limit()
    {
        Order order = AnUnpaidOrder();

        Check(order, 100m, Limit.AddMinutes(-1));

        order.PriceHeldUntil.ShouldBe(Limit);
    }

    [Fact]
    public void With_less_than_a_minute_left_the_order_is_out_of_time()
    {
        Order order = AnUnpaidOrder();

        Check(order, 100m, Limit.AddSeconds(-59));

        ShouldBeCancelled(order, CancellationReason.PaymentTimeout);
        order.DomainEvents.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(99)]
    [InlineData(101)]
    public void Prices_that_moved_are_said_to_have_moved_and_nothing_else_changes(decimal lamp)
    {
        Order order = AnUnpaidOrder();

        Check(order, lamp);

        order.PriceHeldUntil.ShouldBe(Now);
        order.Total.ShouldBe(Eur(100m));
        order.DomainEvents.ShouldHaveSingleItem().ShouldBe(new OrderPricesMovedDomainEvent(order.Id, 1, Now));
    }

    [Fact]
    public void A_lower_price_is_taken_without_a_question_and_begins_the_next_attempt()
    {
        Order order = AnUnpaidOrder();

        Reprice(order, 90m);

        order.Total.ShouldBe(Eur(90m));
        order.AuthorisationAmount.ShouldBe(Eur(90m));
        order.PaymentAttempt.ShouldBe(2);
        order.PriceHeldUntil.ShouldBe(Now + Window);
        order.Revision.ShouldBe(0, "it is no amendment");
        OrderRepricedDomainEvent repriced =
            order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<OrderRepricedDomainEvent>();
        repriced.Attempt.ShouldBe(2);
        repriced.Total.ShouldBe(Eur(90m));
        repriced.AuthorisationAmount.ShouldBe(Eur(90m));
        repriced.PreviousTotal.ShouldBe(Eur(100m));
        repriced.PriceHeldUntil.ShouldBe(Now + Window);
        repriced.ProposalId.ShouldBeNull();
        repriced.Lines.ShouldHaveSingleItem().UnitPrice.ShouldBe(Eur(90m));
    }

    [Fact]
    public void Prices_back_at_what_was_held_still_begin_the_next_attempt()
    {
        Order order = AnUnpaidOrder();

        Reprice(order, 100m);

        order.PaymentAttempt.ShouldBe(2);
        OrderRepricedDomainEvent repriced =
            order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<OrderRepricedDomainEvent>();
        repriced.Total.ShouldBe(Eur(100m));
        repriced.PreviousTotal.ShouldBe(Eur(100m));
    }

    [Fact]
    public void A_payment_of_a_new_price_needs_the_shortest_window()
    {
        Order inTime = AnUnpaidOrder();
        Reprice(inTime, 90m, Limit.AddMinutes(-10));
        inTime.PriceHeldUntil.ShouldBe(Limit);

        Order late = AnUnpaidOrder();
        Reprice(late, 90m, Limit.AddMinutes(-10).AddSeconds(1));
        late.Total.ShouldBe(Eur(100m));
        ShouldBeCancelled(late, CancellationReason.PaymentTimeout);
    }

    [Fact]
    public void A_higher_price_is_put_to_the_customer_and_changes_nothing()
    {
        Order order = AnUnpaidOrder();

        Reprice(order, 120m);

        order.Total.ShouldBe(Eur(100m));
        order.AuthorisationAmount.ShouldBe(Eur(100m));
        order.PaymentAttempt.ShouldBe(1);
        PriceProposal proposal = order.PriceProposals.ShouldHaveSingleItem();
        proposal.State.ShouldBe(ProposalState.Open);
        proposal.Attempt.ShouldBe(2);
        proposal.Total.ShouldBe(120m);
        proposal.AuthorisationAmount.ShouldBe(120m);
        proposal.ProposedAt.ShouldBe(Now);
        proposal.ExpiresAt.ShouldBe(Now + Consent);
        proposal.Lines.ShouldBe([new ProposedLinePrice(order.Lines[0].Id, 100m, 120m)]);

        OrderPriceProposedDomainEvent raised =
            order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<OrderPriceProposedDomainEvent>();
        raised.ProposalId.ShouldBe(proposal.Id);
        raised.Attempt.ShouldBe(2);
        raised.HeldTotal.ShouldBe(Eur(100m));
        raised.Total.ShouldBe(Eur(120m));
        raised.HeldAuthorisationAmount.ShouldBe(Eur(100m));
        raised.AuthorisationAmount.ShouldBe(Eur(120m));
        raised.ExpiresAt.ShouldBe(Now + Consent);
        raised.Lines.ShouldBe([new ProposedPriceSnapshot(order.Lines[0].Id, Lamp, Eur(100m), Eur(120m))]);
    }

    [Fact]
    public void A_question_leaves_time_to_pay_and_a_minute_to_answer()
    {
        Order inTime = AnUnpaidOrder();
        Proposed(inTime, now: Limit.AddMinutes(-11)).ExpiresAt.ShouldBe(Limit.AddMinutes(-10));

        Order late = AnUnpaidOrder();
        Reprice(late, 120m, Limit.AddMinutes(-11).AddSeconds(1));
        late.PriceProposals.ShouldBeEmpty();
        ShouldBeCancelled(late, CancellationReason.PaymentTimeout);
    }

    [Theory]
    [InlineData(999.99, false)]
    [InlineData(1000, true)]
    public void A_price_no_order_may_come_to_is_not_asked_about(decimal lamp, bool cancelled)
    {
        Order order = AnUnpaidOrder();

        Reprice(order, lamp);

        order.PriceProposals.Count.ShouldBe(cancelled ? 0 : 1);
        if (cancelled)
            ShouldBeCancelled(order, CancellationReason.PriceDeclined);
    }

    [Fact]
    public void Accepting_applies_the_price_that_was_shown_and_begins_the_next_attempt()
    {
        Order order = AnUnpaidOrder();
        PriceProposal proposal = Proposed(order);
        DateTimeOffset at = Now.AddMinutes(5);

        order.AcceptPrice(proposal.Id, at);

        proposal.State.ShouldBe(ProposalState.Accepted);
        proposal.ClosedAt.ShouldBe(at);
        order.OpenPriceProposal.ShouldBeNull();
        order.Status.ShouldBe(OrderStatus.AwaitingPayment);
        order.Total.ShouldBe(Eur(120m));
        order.AuthorisationAmount.ShouldBe(Eur(120m));
        order.PaymentAttempt.ShouldBe(2);
        order.PriceHeldUntil.ShouldBe(at + Window);
        order.DomainEvents.Select(e => e.GetType()).ShouldBe(
            [typeof(OrderPriceProposalClosedDomainEvent), typeof(OrderRepricedDomainEvent)]);
        order.DomainEvents.OfType<OrderPriceProposalClosedDomainEvent>().Single()
            .Outcome.ShouldBe(ProposalState.Accepted);
        OrderRepricedDomainEvent repriced = order.DomainEvents.OfType<OrderRepricedDomainEvent>().Single();
        repriced.ProposalId.ShouldBe(proposal.Id);
        repriced.PreviousTotal.ShouldBe(Eur(100m));
        repriced.Total.ShouldBe(Eur(proposal.Total));
        repriced.AuthorisationAmount.ShouldBe(Eur(proposal.AuthorisationAmount));
    }

    [Fact]
    public void Accepting_at_the_last_moment_leaves_the_shortest_window()
    {
        Order order = AnUnpaidOrder();
        PriceProposal proposal = Proposed(order, now: Limit.AddMinutes(-11));

        order.AcceptPrice(proposal.Id, proposal.ExpiresAt.AddTicks(-1));

        order.PriceHeldUntil.ShouldBe(Limit);
    }

    [Fact]
    public void Declining_ends_the_order()
    {
        Order order = AnUnpaidOrder();
        PriceProposal proposal = Proposed(order);

        order.DeclinePrice(proposal.Id, Now.AddMinutes(1));

        proposal.State.ShouldBe(ProposalState.Declined);
        order.DomainEvents.OfType<OrderPriceProposalClosedDomainEvent>().Single().ProposedAt.ShouldBe(Now);
        ShouldBeCancelled(order, CancellationReason.PriceDeclined);
        order.DomainEvents.Select(e => e.GetType()).ShouldBe(
            [typeof(OrderPriceProposalClosedDomainEvent), typeof(OrderCancelledDomainEvent)]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_same_answer_again_changes_nothing_and_the_other_is_refused(bool accept)
    {
        Order order = AnUnpaidOrder();
        PriceProposal proposal = Proposed(order);
        Answer(order, proposal.Id, accept, Now);
        order.ClearDomainEvents();

        Answer(order, proposal.Id, accept, proposal.ExpiresAt.AddMinutes(1));

        order.DomainEvents.ShouldBeEmpty();
        order.PaymentAttempt.ShouldBe(accept ? 2 : 1);
        Should.Throw<DomainException>(() => Answer(order, proposal.Id, !accept, Now));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_answer_after_its_time_is_refused(bool accept)
    {
        Order order = AnUnpaidOrder();
        PriceProposal proposal = Proposed(order);

        Should.Throw<DomainException>(() => Answer(order, proposal.Id, accept, proposal.ExpiresAt));

        proposal.State.ShouldBe(ProposalState.Open);
        order.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void An_answer_to_a_proposal_the_order_never_had_is_refused() =>
        Should.Throw<DomainException>(
            () => AnUnpaidOrder().AcceptPrice(new ProposalId(Guid.CreateVersion7()), Now));

    [Fact]
    public void A_wait_nobody_answered_ends_the_order_as_unanswered()
    {
        Order order = AnUnpaidOrder();
        PriceProposal proposal = Proposed(order);

        order.ExpirePriceWait(1, Now);

        proposal.State.ShouldBe(ProposalState.Expired);
        ShouldBeCancelled(order, CancellationReason.PriceUnanswered);
        order.DomainEvents.OfType<OrderPriceProposalClosedDomainEvent>().ShouldHaveSingleItem()
            .Outcome.ShouldBe(ProposalState.Expired);
    }

    [Fact]
    public void A_wait_in_which_nobody_was_asked_ends_the_order_as_unpaid()
    {
        Order order = AnUnpaidOrder();

        order.ExpirePriceWait(1, Now);

        ShouldBeCancelled(order, CancellationReason.PaymentTimeout);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void How_an_unpaid_order_ends_says_whether_its_price_was_held(bool held)
    {
        Order paid = AnUnpaidOrder(held);
        paid.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        paid.DomainEvents.OfType<OrderConfirmedDomainEvent>().Single().PriceHeld.ShouldBe(held);

        Order lapsed = AnUnpaidOrder(held);
        lapsed.Cancel(CancellationReason.PaymentTimeout, CancellationOrigin.Workflow, Now);
        lapsed.DomainEvents.OfType<OrderCancelledDomainEvent>().Single().PriceHeld.ShouldBe(held);
    }

    [Fact]
    public void A_wait_that_ends_behind_the_acceptance_changes_nothing()
    {
        Order order = AnUnpaidOrder();
        order.AcceptPrice(Proposed(order).Id, Now);
        order.ClearDomainEvents();

        order.ExpirePriceWait(1, Now);

        order.Status.ShouldBe(OrderStatus.AwaitingPayment);
        order.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void An_order_cancelled_with_a_question_open_closes_it_as_cancelled()
    {
        Order order = AnUnpaidOrder();
        PriceProposal proposal = Proposed(order);

        order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now);

        proposal.State.ShouldBe(ProposalState.Cancelled);
        order.DomainEvents.OfType<OrderPriceProposalClosedDomainEvent>().ShouldHaveSingleItem()
            .Outcome.ShouldBe(ProposalState.Cancelled);
        Should.Throw<DomainException>(() => order.AcceptPrice(proposal.Id, Now));
        Should.Throw<DomainException>(() => order.DeclinePrice(proposal.Id, Now));
    }

    [Fact]
    public void A_payment_confirmed_with_a_question_open_is_a_defect()
    {
        Order order = AnUnpaidOrder();
        Proposed(order);

        Should.Throw<DomainException>(() => order.ConfirmPayment(PaymentReference.Of("pay-1"), Now));

        order.Status.ShouldBe(OrderStatus.AwaitingPayment);
    }

    [Fact]
    public void A_confirmation_that_names_no_amount_holds_the_new_one()
    {
        Order order = AnUnpaidOrder();
        order.AcceptPrice(Proposed(order).Id, Now);

        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);

        order.HeldAmount.ShouldBe(Eur(120m));
    }

    [Fact]
    public void A_capture_of_the_new_price_is_recorded_once()
    {
        // The live attempt's capture names no sequence, as a first payment's names none (ADR-413).
        Order order = AnUnpaidOrder();
        order.AcceptPrice(Proposed(order).Id, Now);
        order.ConfirmPayment(PaymentReference.Of("pay-2"), Now);
        order.ClearDomainEvents();

        order.RecordCapture(0, 120m);
        order.RecordCapture(0, 120m);

        (order.Total, order.HeldAmount).ShouldBe((Eur(120m), Eur(120m)));
        order.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void An_open_question_is_asked_once()
    {
        Order order = AnUnpaidOrder();
        Proposed(order);

        Reprice(order, 90m);
        Check(order, 100m);

        order.PriceProposals.ShouldHaveSingleItem().State.ShouldBe(ProposalState.Open);
        order.DomainEvents.ShouldBeEmpty();
    }

    // The attempt each command would name for an order on its first is 1, 2 and 1.
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Another_attempt_changes_nothing(int attempt) =>
        ShouldChangeNothing(AnUnpaidOrder(), attempt);

    [Fact]
    public void An_order_held_to_no_time_is_left_alone() => ShouldChangeNothing(AnUnpaidOrder(held: false), 1);

    [Fact]
    public void An_order_that_no_longer_waits_for_its_payment_is_left_alone()
    {
        Order order = AnUnpaidOrder();
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        order.ClearDomainEvents();

        ShouldChangeNothing(order, 1);
    }

    [Fact]
    public void A_discount_cut_by_a_low_price_is_whole_again_at_a_higher_one()
    {
        Order order = AnUnpaidOrder(discount: 50m);

        Reprice(order, 30m);
        order.Total.ShouldBe(Eur(0m));
        order.DiscountTotal.ShouldBe(Eur(30m));

        Reprice(order, 80m, attempt: 3);
        PriceProposal proposal = order.OpenPriceProposal.ShouldNotBeNull();
        proposal.Total.ShouldBe(30m);
        order.AcceptPrice(proposal.Id, Now);
        order.Total.ShouldBe(Eur(30m));
        order.DiscountTotal.ShouldBe(Eur(50m));
        order.PaymentAttempt.ShouldBe(3);
    }

    private static void ShouldChangeNothing(Order order, int attempt)
    {
        OrderStatus status = order.Status;
        DateTimeOffset? heldUntil = order.PriceHeldUntil;

        Check(order, 100m, attempt: attempt);
        Check(order, 120m, attempt: attempt);
        Reprice(order, 90m, attempt: attempt + 1);
        Reprice(order, 120m, attempt: attempt + 1);
        order.ExpirePriceWait(attempt, Now);

        order.Status.ShouldBe(status);
        order.PriceHeldUntil.ShouldBe(heldUntil);
        order.Total.ShouldBe(Eur(100m));
        order.PriceProposals.ShouldBeEmpty();
        order.DomainEvents.ShouldBeEmpty();
    }

    private static void Answer(Order order, ProposalId id, bool accept, DateTimeOffset at)
    {
        if (accept)
            order.AcceptPrice(id, at);
        else
            order.DeclinePrice(id, at);
    }
}

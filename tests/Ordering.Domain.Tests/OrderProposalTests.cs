using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary><see cref="Order.Propose"/> and the ways a proposal ends: an amendment the customer has to agree to
/// (ADR-335).</summary>
public class OrderProposalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    // Apples by the kilogram at 4.00, bound 2.2 kg; bread by the piece at 2.50, bound 3. Their bounds come to the
    // 16.30 held.
    private static Order AConfirmedOrder(SubstitutionPolicy substitution = SubstitutionPolicy.Ask)
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [
                new(ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0.1m),
                new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)
            ],
            "EUR",
            [],
            Now,
            substitution);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        order.ClearDomainEvents();
        return order;
    }

    private static OrderLine Apples(Order order) => order.Lines[0];

    private static OrderLine Bread(Order order) => order.Lines[1];

    // Wheat bread by the piece at 2.40, in place of the loaves ordered.
    private static OrderAddition Wheat(Order order, decimal quantity = 3m) =>
        new(ProductId.New(), UnitsOfMeasure.Piece, quantity, Money.Of(2.40m, "EUR"), Bread(order).Id);

    private static AmendmentProposal Proposed(Order order)
    {
        order.Propose(Guid.CreateVersion7(), [(Apples(order).Id, 1.9m)], Now, Timeout, [Wheat(order)]);
        AmendmentProposal proposal = order.OpenProposal.ShouldNotBeNull();
        order.ClearDomainEvents();
        return proposal;
    }

    [Fact]
    public void A_proposal_changes_nothing_and_raises_every_line_as_it_would_stand()
    {
        Order order = AConfirmedOrder();
        Guid amendment = Guid.CreateVersion7();
        OrderAddition wheat = Wheat(order);

        order.Propose(amendment, [(Apples(order).Id, 1.9m)], Now, Timeout, [wheat]);

        order.Lines.Select(l => l.Quantity).ShouldBe([2m, 3m]);
        order.Total.ShouldBe(Money.Of(15.50m, "EUR"));
        order.Revision.ShouldBe(0);
        order.Amendments.ShouldBe([amendment]);

        AmendmentProposal proposal = order.Proposals.ShouldHaveSingleItem();
        proposal.Id.Value.ShouldBe(amendment);
        proposal.State.ShouldBe(ProposalState.Open);
        proposal.Total.ShouldBe(14.80m);
        proposal.ProposedAt.ShouldBe(Now);
        proposal.ExpiresAt.ShouldBe(Now + Timeout);
        proposal.ClosedAt.ShouldBeNull();

        OrderAmendmentProposedDomainEvent raised =
            order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<OrderAmendmentProposedDomainEvent>();
        raised.ProposalId.ShouldBe(proposal.Id);
        raised.Total.ShouldBe(Money.Of(14.80m, "EUR"));
        raised.HeldAmount.ShouldBe(Money.Of(16.30m, "EUR"));
        raised.ExpiresAt.ShouldBe(Now + Timeout);
        raised.Lines.Select(l => (l.ProductId, l.CurrentQuantity, l.Quantity, l.UnitPrice.Amount, l.Replaces))
            .ShouldBe(
            [
                (Apples(order).ProductId, 2m, 1.9m, 4m, null),
                (Bread(order).ProductId, 3m, 0m, 2.50m, null),
                (wheat.Product, 0m, 3m, 2.40m, Bread(order).Id)
            ]);
    }

    [Fact]
    public void Accepting_applies_what_was_proposed_under_the_ids_it_was_proposed_with()
    {
        Order order = AConfirmedOrder();
        AmendmentProposal proposal = Proposed(order);
        OrderLineId added = proposal.Lines.Single(l => l.Replaces is not null).LineId;

        order.AcceptProposal(proposal.Id, Now.AddMinutes(1), Timeout);

        order.OpenProposal.ShouldBeNull();
        proposal.State.ShouldBe(ProposalState.Accepted);
        proposal.ClosedAt.ShouldBe(Now.AddMinutes(1));
        order.Revision.ShouldBe(1);
        order.Total.ShouldBe(Money.Of(14.80m, "EUR"), "the total the customer was shown");
        order.Lines.Select(l => l.Quantity).ShouldBe([1.9m, 0m, 3m]);
        OrderLine wheat = order.Lines[2];
        wheat.Id.ShouldBe(added);
        wheat.OrderedQuantity.ShouldBe(0m);
        wheat.UpperBound.ShouldBe(3m);
        wheat.Replaces.ShouldBe(Bread(order).Id);

        order.DomainEvents.Select(e => e.GetType()).ShouldBe(
            [typeof(OrderAmendmentAcceptedDomainEvent), typeof(OrderAmendedDomainEvent)]);
        order.DomainEvents.OfType<OrderAmendmentAcceptedDomainEvent>().Single().Total
            .ShouldBe(Money.Of(14.80m, "EUR"));
        order.DomainEvents.OfType<OrderAmendedDomainEvent>().Single().Revision.ShouldBe(1);
    }

    [Fact]
    public void Each_other_ending_leaves_the_order_as_it_was_and_says_which_it_is()
    {
        (Action<Order, ProposalId> End, ProposalState State)[] endings =
        [
            ((o, id) => o.DeclineProposal(id, Now), ProposalState.Declined),
            ((o, id) => o.WithdrawProposal(id, Now), ProposalState.Withdrawn),
            ((o, id) => o.ExpireProposal(id, Now), ProposalState.Expired),
            (
                (o, _) => o.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now),
                ProposalState.Cancelled)
        ];

        foreach ((Action<Order, ProposalId> end, ProposalState state) in endings)
        {
            Order order = AConfirmedOrder();
            AmendmentProposal proposal = Proposed(order);

            end(order, proposal.Id);

            proposal.State.ShouldBe(state);
            order.OpenProposal.ShouldBeNull();
            order.Lines.Select(l => l.Quantity).ShouldBe([2m, 3m]);
            order.Revision.ShouldBe(0);
            OrderAmendmentClosedDomainEvent closed =
                order.DomainEvents.OfType<OrderAmendmentClosedDomainEvent>().ShouldHaveSingleItem();
            closed.ProposalId.ShouldBe(proposal.Id);
            closed.Outcome.ShouldBe(state);
        }
    }

    [Fact]
    public void A_proposal_is_not_accepted_from_the_instant_it_expires_though_its_timer_has_not_come()
    {
        Order order = AConfirmedOrder();
        AmendmentProposal proposal = Proposed(order);

        Should.Throw<DomainException>(() => order.AcceptProposal(proposal.Id, Now + Timeout, Timeout));

        order.OpenProposal.ShouldNotBeNull("the timer closes it, and the customer may still say no");
        order.Revision.ShouldBe(0);
        order.AcceptProposal(proposal.Id, Now + Timeout - TimeSpan.FromTicks(1), Timeout);
    }

    [Fact]
    public void A_closed_proposal_takes_no_second_answer_and_a_late_timer_changes_nothing()
    {
        Order order = AConfirmedOrder();
        AmendmentProposal proposal = Proposed(order);
        order.DeclineProposal(proposal.Id, Now);
        order.ClearDomainEvents();

        Should.Throw<DomainException>(() => order.AcceptProposal(proposal.Id, Now, Timeout));
        Should.Throw<DomainException>(() => order.WithdrawProposal(proposal.Id, Now));
        order.ExpireProposal(proposal.Id, Now + Timeout);

        proposal.State.ShouldBe(ProposalState.Declined);
        order.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void An_earlier_proposals_timer_leaves_the_one_after_it_open()
    {
        Order order = AConfirmedOrder();
        AmendmentProposal first = Proposed(order);
        order.WithdrawProposal(first.Id, Now);
        AmendmentProposal second = Proposed(order);

        order.ExpireProposal(first.Id, Now + Timeout);

        order.OpenProposal.ShouldBe(second);
        order.Proposals.Count.ShouldBe(2, "what became of the first is kept");
    }

    [Fact]
    public void An_open_proposal_holds_back_every_amendment_and_the_packing()
    {
        Order order = AConfirmedOrder();
        AmendmentProposal proposal = Proposed(order);

        Should.Throw<DomainException>(() => order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 1.8m)], Now));
        Should.Throw<DomainException>(() =>
            order.Propose(Guid.CreateVersion7(), [], Now, Timeout, [Wheat(order, 1m)]));
        Should.Throw<DomainException>(() => order.MarkPacked(Now));

        order.DeclineProposal(proposal.Id, Now);
        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 1.8m)], Now);
        order.MarkPacked(Now);
        order.Status.ShouldBe(OrderStatus.Packed);
    }

    [Fact]
    public void A_repeated_amendment_proposes_once_however_the_first_ended()
    {
        Order order = AConfirmedOrder();
        Guid amendment = Guid.CreateVersion7();
        order.Propose(amendment, [], Now, Timeout, [Wheat(order)]);
        order.Propose(amendment, [], Now, Timeout, [Wheat(order)]);
        order.DeclineProposal(new ProposalId(amendment), Now);

        order.Propose(amendment, [], Now, Timeout, [Wheat(order)]);

        order.Proposals.ShouldHaveSingleItem().State.ShouldBe(ProposalState.Declined);
        order.DomainEvents.OfType<OrderAmendmentProposedDomainEvent>().ShouldHaveSingleItem();
    }

    [Fact]
    public void A_line_taken_past_its_bound_waits_for_the_customer_and_is_theirs_at_what_they_accepted()
    {
        // 16.30 is held, which is enough for more apples than the bound allows once the bread has come down.
        Order order = AConfirmedOrder(SubstitutionPolicy.Refuse);
        (OrderLineId, decimal)[] more = [(Apples(order).Id, 3m), (Bread(order).Id, 1m)];

        order.NeedsConsent([(Apples(order).Id, 2.2m)], []).ShouldBeFalse();
        order.NeedsConsent(more, []).ShouldBeTrue("a bound is the customer's, whatever they said of substitutes");
        order.Propose(Guid.CreateVersion7(), more, Now, Timeout);
        order.AcceptProposal(order.OpenProposal!.Id, Now, Timeout);

        Apples(order).Quantity.ShouldBe(3m);
        Apples(order).UpperBound.ShouldBe(2.2m, "what was agreed at checkout does not move");
        order.NeedsConsent([(Apples(order).Id, 3m)], []).ShouldBeFalse("they accepted three");
        order.NeedsConsent([(Apples(order).Id, 3.1m)], []).ShouldBeTrue();
    }

    [Theory]
    [InlineData(SubstitutionPolicy.Allow, false)]
    [InlineData(SubstitutionPolicy.Ask, true)]
    public void Only_a_customer_who_said_ask_is_asked_about_a_product(SubstitutionPolicy substitution, bool asked)
    {
        Order order = AConfirmedOrder(substitution);

        order.NeedsConsent([], [Wheat(order)]).ShouldBe(asked);
    }

    [Fact]
    public void One_who_refused_substitutes_is_not_asked_about_one()
    {
        Order order = AConfirmedOrder(SubstitutionPolicy.Refuse);

        Should.Throw<DomainException>(() => order.NeedsConsent([], [Wheat(order)]));
    }

    [Fact]
    public void Asking_lifts_neither_a_refusal_of_substitutes_nor_the_amount_held()
    {
        Order refusing = AConfirmedOrder(SubstitutionPolicy.Refuse);
        Order asking = AConfirmedOrder();

        Should.Throw<DomainException>(() =>
            refusing.Propose(Guid.CreateVersion7(), [], Now, Timeout, [Wheat(refusing)]));
        // 8.00 of apples and four loaves at 2.40 are 17.60, and 16.30 is held.
        Should.Throw<DomainException>(() =>
            asking.Propose(Guid.CreateVersion7(), [], Now, Timeout, [Wheat(asking, 4m)]));

        foreach (Order order in new[] { refusing, asking })
        {
            order.Proposals.ShouldBeEmpty();
            order.Amendments.ShouldBeEmpty();
            order.DomainEvents.ShouldBeEmpty();
        }
    }
}

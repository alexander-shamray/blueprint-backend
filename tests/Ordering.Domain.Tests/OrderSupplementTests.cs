using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>A proposal above the amount held: accepted, it waits for its supplement, and is applied once that is paid
/// (ADR-379).</summary>
public class OrderSupplementTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    // Three loaves at 2.50, so 7.50 is held.
    private static Order AConfirmedOrder()
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)],
            "EUR",
            [],
            Now,
            SubstitutionPolicy.Allow);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        order.ClearDomainEvents();
        return order;
    }

    private static AmendmentProposal Proposed(Order order, decimal loaves = 5m)
    {
        order.Propose(Guid.CreateVersion7(), [(order.Lines[0].Id, loaves)], Now, Timeout, mayExceedHeld: true);
        AmendmentProposal proposal = order.OpenProposal.ShouldNotBeNull();
        order.ClearDomainEvents();
        return proposal;
    }

    private static AmendmentProposal Accepted(Order order, decimal loaves = 5m)
    {
        AmendmentProposal proposal = Proposed(order, loaves);
        order.AcceptProposal(proposal.Id, Now.AddMinutes(1), Timeout);
        order.ClearDomainEvents();
        return proposal;
    }

    [Fact]
    public void The_customers_yes_asks_for_what_the_hold_lacks_and_changes_no_line()
    {
        Order order = AConfirmedOrder();
        AmendmentProposal proposal = Proposed(order);

        order.AcceptProposal(proposal.Id, Now.AddMinutes(1), Timeout);

        proposal.State.ShouldBe(ProposalState.AwaitingPayment);
        proposal.AcceptedAt.ShouldBe(Now.AddMinutes(1));
        proposal.ClosedAt.ShouldBeNull();
        order.OpenProposal.ShouldBeNull("there is nothing left to answer");
        order.PendingProposal.ShouldBe(proposal);
        (order.Revision, order.Total.Amount, order.HeldAmount!.Value.Amount).ShouldBe((0, 7.50m, 7.50m));
        OrderAmendmentAcceptedDomainEvent accepted =
            order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<OrderAmendmentAcceptedDomainEvent>();
        accepted.Total.ShouldBe(Money.Of(12.50m, "EUR"));
        accepted.Supplement.ShouldBe(
            new Supplement(1, Money.Of(5m, "EUR"), Now.AddMinutes(6)),
            "the wait counts from the acceptance");
        accepted.ProposedAt.ShouldBe(Now);
    }

    [Fact]
    public void Its_payment_applies_the_amendment_and_is_held_beside_the_first()
    {
        Order order = AConfirmedOrder();
        AmendmentProposal proposal = Accepted(order);

        order.ApplySupplement(1, Now.AddMinutes(2));

        proposal.State.ShouldBe(ProposalState.Accepted);
        proposal.ClosedAt.ShouldBe(Now.AddMinutes(2));
        order.PendingProposal.ShouldBeNull();
        (order.Revision, order.Total.Amount, order.HeldAmount!.Value.Amount).ShouldBe((1, 12.50m, 12.50m));
        OrderAmendedDomainEvent amended =
            order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<OrderAmendedDomainEvent>();
        amended.SupplementSequence.ShouldBe(1);
        amended.OrderedTotal.ShouldBe(Money.Of(7.50m, "EUR"), "as it was placed, whatever was amended since");
        order.MarkPacked(Now.AddMinutes(3));
    }

    [Fact]
    public void One_that_is_not_paid_leaves_the_order_as_it_was()
    {
        Order order = AConfirmedOrder();
        AmendmentProposal proposal = Accepted(order);

        order.CloseUnpaid(1, Now.AddMinutes(2));

        proposal.State.ShouldBe(ProposalState.Unpaid);
        (order.Revision, order.Total.Amount, order.HeldAmount!.Value.Amount).ShouldBe((0, 7.50m, 7.50m));
        OrderAmendmentClosedDomainEvent closed =
            order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<OrderAmendmentClosedDomainEvent>();
        (closed.Outcome, closed.SupplementSequence).ShouldBe((ProposalState.Unpaid, 1));
    }

    [Fact]
    public void The_order_stands_still_until_it_is_paid_or_given_up()
    {
        Order order = AConfirmedOrder();
        AmendmentProposal proposal = Accepted(order);

        Should.Throw<DomainException>(() => order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 2m)], Now));
        Should.Throw<DomainException>(() => order.MarkPacked(Now));
        Should.Throw<DomainException>(() => order.AcceptProposal(proposal.Id, Now, Timeout));
        Should.Throw<DomainException>(() => order.DeclineProposal(proposal.Id, Now));
        order.ExpireProposal(proposal.Id, Now + Timeout);
        proposal.State.ShouldBe(ProposalState.AwaitingPayment, "the answer's timer has nothing to say of a payment");

        order.WithdrawProposal(proposal.Id, Now);

        proposal.State.ShouldBe(ProposalState.Withdrawn);
        order.DomainEvents.OfType<OrderAmendmentClosedDomainEvent>().ShouldHaveSingleItem()
            .SupplementSequence.ShouldBe(1);
        order.MarkPacked(Now);
    }

    [Fact]
    public void A_cancellation_ends_it_and_a_payment_that_comes_after_any_end_changes_nothing()
    {
        Action<Order, ProposalId>[] endings =
        [
            (o, _) => o.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now),
            (o, id) => o.WithdrawProposal(id, Now),
            (o, _) => o.CloseUnpaid(1, Now)
        ];

        foreach (Action<Order, ProposalId> end in endings)
        {
            Order order = AConfirmedOrder();
            AmendmentProposal proposal = Accepted(order);
            end(order, proposal.Id);
            ProposalState ended = proposal.State;
            order.DomainEvents.OfType<OrderAmendmentClosedDomainEvent>().ShouldHaveSingleItem()
                .SupplementSequence.ShouldBe(1, "so Payments gives the money back");
            order.ClearDomainEvents();

            order.ApplySupplement(1, Now);
            order.CloseUnpaid(1, Now);

            proposal.State.ShouldBe(ended);
            order.HeldAmount.ShouldBe(Money.Of(7.50m, "EUR"));
            order.DomainEvents.ShouldBeEmpty();
        }
    }

    [Fact]
    public void Each_supplement_has_a_number_of_its_own_and_a_verdict_on_another_leaves_it_waiting()
    {
        Order order = AConfirmedOrder();
        Accepted(order);
        order.CloseUnpaid(1, Now);
        AmendmentProposal second = Accepted(order, 4m);

        second.SupplementSequence.ShouldBe(2, "a number is never used again, paid or not");
        order.ApplySupplement(1, Now);
        order.CloseUnpaid(1, Now);
        second.State.ShouldBe(ProposalState.AwaitingPayment);

        order.ApplySupplement(2, Now);
        order.HeldAmount.ShouldBe(Money.Of(10m, "EUR"));
        Accepted(order).SupplementSequence.ShouldBe(3);
        order.PendingProposal!.SupplementAmount.ShouldBe(2.50m, "the second is held already");
    }

    [Fact]
    public void The_packing_names_each_supplement_that_was_paid_and_none_that_was_not()
    {
        Order order = AConfirmedOrder();
        Accepted(order);
        order.CloseUnpaid(1, Now);
        Accepted(order, 4m);
        order.ApplySupplement(2, Now);
        order.WithdrawProposal(Accepted(order).Id, Now);
        Accepted(order);
        order.ApplySupplement(4, Now);

        order.MarkPacked(Now);

        order.DomainEvents.OfType<OrderPackedDomainEvent>().ShouldHaveSingleItem()
            .SupplementSequences.ShouldBe([2, 4]);
    }

    [Fact]
    public void An_order_paid_once_packs_with_no_supplement()
    {
        Order order = AConfirmedOrder();
        order.AcceptProposal(Proposed(order, 2m).Id, Now, Timeout);

        order.MarkPacked(Now);

        order.DomainEvents.OfType<OrderPackedDomainEvent>().ShouldHaveSingleItem()
            .SupplementSequences.ShouldNotBeNull().ShouldBeEmpty("a proposal within the hold asks for no payment");
    }

    [Fact]
    public void An_order_lowered_after_its_capture_and_raised_again_asks_for_the_difference()
    {
        Order order = AConfirmedOrder();
        order.RecordCapture(0, 7.50m);
        order.HeldAmount.ShouldBe(Money.Of(7.50m, "EUR"), "a capture alone gives nothing back");

        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 1m)], Now);

        order.HeldAmount.ShouldBe(Money.Of(2.50m, "EUR"), "Payments refunds what the amendment took off");
        order.NeedsConsent([(order.Lines[0].Id, 3m)], []).ShouldBeTrue();
        Should.Throw<DomainException>(() => order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 3m)], Now));

        Accepted(order, 3m).SupplementAmount.ShouldBe(5m);
        order.ApplySupplement(1, Now);

        (order.Total, order.HeldAmount).ShouldBe((Money.Of(7.50m, "EUR"), Money.Of(7.50m, "EUR")));
    }

    [Fact]
    public void One_lowered_before_any_capture_is_raised_again_within_what_is_still_held()
    {
        Order order = AConfirmedOrder();
        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 1m)], Now);
        order.HeldAmount.ShouldBe(Money.Of(7.50m, "EUR"));

        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 3m)], Now);

        order.Total.ShouldBe(Money.Of(7.50m, "EUR"));
    }

    [Fact]
    public void A_capture_heard_of_behind_the_amendment_lowers_the_amount_held_then()
    {
        Order order = AConfirmedOrder();
        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 1m)], Now);
        order.ClearDomainEvents();

        order.RecordCapture(0, 7.50m);
        order.RecordCapture(0, 7.50m);

        order.HeldAmount.ShouldBe(Money.Of(2.50m, "EUR"));
        order.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_capture_heard_of_while_a_supplement_is_waited_for_counts_once_that_has_ended()
    {
        Order order = AConfirmedOrder();
        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 1m)], Now);
        Accepted(order);

        order.RecordCapture(0, 7.50m);
        order.HeldAmount.ShouldBe(Money.Of(7.50m, "EUR"), "the supplement was computed from it");

        order.CloseUnpaid(1, Now);

        order.HeldAmount.ShouldBe(Money.Of(2.50m, "EUR"));
    }

    [Fact]
    public void A_proposal_put_before_the_capture_was_heard_of_asks_for_the_difference_as_it_is_accepted()
    {
        Order order = AConfirmedOrder();
        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 1m)], Now);
        order.Propose(Guid.CreateVersion7(), [(order.Lines[0].Id, 3m)], Now, TimeSpan.FromHours(1));

        order.RecordCapture(0, 7.50m);
        order.AcceptProposal(order.PendingProposal!.Id, Now, TimeSpan.FromHours(1));

        order.PendingProposal!.SupplementAmount.ShouldBe(5m);
        order.Total.ShouldBe(Money.Of(2.50m, "EUR"), "nothing is applied unpaid");
    }

    [Fact]
    public void A_channel_that_charges_in_one_step_is_heard_of_before_the_confirmation_and_after_the_packing()
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)],
            "EUR",
            [],
            Now);
        order.ConfirmStock(Now);
        order.RecordCapture(0, 7.50m);
        order.HeldAmount.ShouldBeNull();
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);

        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 2m)], Now);
        order.HeldAmount.ShouldBe(Money.Of(5m, "EUR"));

        order.MarkPacked(Now);
        order.RecordCapture(0, 7.50m);
        order.HeldAmount.ShouldBe(Money.Of(5m, "EUR"));
    }

    // Three loaves, so 7.50 is due, and 10.00 held, which leaves room for a roll.
    private static Order OneHeldAboveItsTotal(params (int Sequence, decimal Kept)[] capturedFirst)
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)],
            "EUR",
            [],
            Now,
            SubstitutionPolicy.Allow);
        order.ConfirmStock(Now);
        foreach ((int sequence, decimal kept) in capturedFirst)
            order.RecordCapture(sequence, kept);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now, 10m);
        order.ClearDomainEvents();
        return order;
    }

    private static void To(Order order, decimal loaves) =>
        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, loaves)], Now);

    private static readonly OrderAddition ARoll =
        new(ProductId.New(), UnitsOfMeasure.Piece, 1m, Money.Of(2.50m, "EUR"));

    private static void AddARoll(Order order) => order.Amend(Guid.CreateVersion7(), [], Now, [ARoll]);

    private static void ShouldHold(Order order, decimal amount, string? why = null) =>
        order.HeldAmount.ShouldBe(Money.Of(amount, "EUR"), why);

    [Fact]
    public void A_capture_for_less_than_the_hold_leaves_only_what_it_took()
    {
        Order order = OneHeldAboveItsTotal();
        order.NeedsConsent([], [ARoll]).ShouldBeFalse();

        order.RecordCapture(0, 7.50m);

        ShouldHold(order, 7.50m);
        order.NeedsConsent([], [ARoll]).ShouldBeTrue("nothing holds the roll");
        Should.Throw<DomainException>(() => AddARoll(order));
        Accepted(order, 4m).SupplementAmount.ShouldBe(2.50m);
    }

    [Fact]
    public void A_capture_of_the_whole_hold_still_covers_a_raise_within_it()
    {
        Order order = OneHeldAboveItsTotal();
        order.RecordCapture(0, 10m);
        ShouldHold(order, 10m, "nothing goes back before an amendment");

        AddARoll(order);

        order.Total.ShouldBe(Money.Of(10m, "EUR"));
    }

    [Fact]
    public void One_heard_of_before_the_confirmation_counts_from_it() =>
        ShouldHold(OneHeldAboveItsTotal((0, 7.50m)), 7.50m);

    [Fact]
    public void A_capture_below_the_total_still_lets_an_amendment_take_something_off()
    {
        Order order = OneHeldAboveItsTotal();
        order.RecordCapture(0, 5m);
        ShouldHold(order, 7.50m, "never below the total");

        To(order, 1m);
        ShouldHold(order, 2.50m);

        Accepted(order, 3m).SupplementAmount.ShouldBe(5m);
    }

    [Fact]
    public void A_repeat_does_not_bring_back_what_an_amendment_gave_back()
    {
        Order order = OneHeldAboveItsTotal();
        order.RecordCapture(0, 10m);
        To(order, 1m);

        order.RecordCapture(0, 10m);
        ShouldHold(order, 2.50m);

        Accepted(order, 3m);
        order.ApplySupplement(1, Now);
        order.RecordCapture(0, 10m);
        ShouldHold(order, 7.50m);
    }

    [Fact]
    public void A_supplements_capture_says_nothing_of_the_first_payment()
    {
        Order order = OneHeldAboveItsTotal();
        Accepted(order);

        order.RecordCapture(1, 2.50m);
        order.CloseUnpaid(1, Now);

        ShouldHold(order, 10m, "nothing was taken of it");
    }

    [Fact]
    public void A_capture_heard_of_while_a_supplement_is_waited_for_counts_once_that_ends()
    {
        Order order = OneHeldAboveItsTotal();
        Accepted(order);

        order.RecordCapture(0, 7.50m);
        ShouldHold(order, 10m, "the supplement was computed from it");

        order.CloseUnpaid(1, Now);
        ShouldHold(order, 7.50m);
    }

    [Fact]
    public void Whatever_happens_the_total_is_never_above_the_amount_held()
    {
        Random random = new(2491);

        for (int run = 0; run < 200; run++)
        {
            Order order = AConfirmedOrder();
            for (int step = 0; step < 20; step++)
            {
                switch (random.Next(6))
                {
                    case 0 when order.PendingProposal is null:
                        decimal loaves = random.Next(1, 9);
                        order.Propose(
                            Guid.CreateVersion7(),
                            [(order.Lines[0].Id, loaves)],
                            Now,
                            Timeout,
                            mayExceedHeld: true);
                        break;
                    case 1 when order.OpenProposal is { } open:
                        order.AcceptProposal(open.Id, Now, Timeout);
                        break;
                    case 2:
                        order.ApplySupplement(random.Next(1, 6), Now);
                        break;
                    case 3 when random.Next(4) == 0:
                        order.CloseUnpaid(random.Next(1, 6), Now);
                        break;
                    case 4 when order.PendingProposal is { } pending && random.Next(4) == 0:
                        order.WithdrawProposal(pending.Id, Now);
                        break;
                    case 5 when random.Next(4) == 0:
                        order.RecordCapture(random.Next(0, 6), random.Next(0, 9) * 2.50m);
                        break;
                }

                order.Total.Amount.ShouldBeLessThanOrEqualTo(order.HeldAmount!.Value.Amount, $"run {run}, step {step}");
            }
        }
    }

    [Fact]
    public void A_claim_that_lapsed_is_told_of_by_the_next_packer_and_a_live_or_released_one_by_nobody()
    {
        Order order = AConfirmedOrder();
        PackerId first = new(Guid.CreateVersion7());
        TimeSpan claim = TimeSpan.FromMinutes(30);

        order.StartPacking(first, Now, claim);
        order.StartPacking(first, Now.AddMinutes(10), claim);
        order.DomainEvents.ShouldBeEmpty();

        order.StartPacking(new PackerId(Guid.CreateVersion7()), Now.AddMinutes(41), claim);

        order.DomainEvents.ShouldHaveSingleItem().ShouldBe(
            new PackingClaimLapsedDomainEvent(order.Id, Now.AddMinutes(10), Now.AddMinutes(41)));
    }
}

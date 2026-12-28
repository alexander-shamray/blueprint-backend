using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>A line of a confirmed order that is filled from another location, and put back where Inventory could not
/// hold it there (ADR-381).</summary>
public class OrderLineMoveTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    private static readonly LocationId Near = new(Guid.CreateVersion7());

    private static readonly LocationId Far = new(Guid.CreateVersion7());

    // Three loaves at 2.50, and nothing else unless a case needs a second line.
    private static Order AnOrder(SubstitutionPolicy substitution = SubstitutionPolicy.Refuse, bool withMilk = false)
    {
        OrderItem bread = new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m);
        OrderItem milk = new(ProductId.New(), UnitsOfMeasure.Piece, 1m, Money.Of(1m, "EUR"), 0m);
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            withMilk ? [bread, milk] : [bread],
            "EUR",
            [],
            Now,
            substitution);
        order.ConfirmStock(Now, order.Lines.ToDictionary(l => l.ProductId, _ => Near));
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        order.ClearDomainEvents();
        return order;
    }

    private static void Move(Order order, LocationId to, decimal quantity = 3m) =>
        order.Amend(
            Guid.CreateVersion7(),
            [(order.Lines[0].Id, quantity)],
            Now,
            moves: [(order.Lines[0].Id, to)]);

    [Theory]
    [InlineData(SubstitutionPolicy.Refuse)]
    [InlineData(SubstitutionPolicy.Ask)]
    [InlineData(SubstitutionPolicy.Allow)]
    public void The_only_line_moves_under_any_policy_at_one_revision_and_the_same_total(SubstitutionPolicy substitution)
    {
        Order order = AnOrder(substitution);

        order.NeedsConsent([(order.Lines[0].Id, 3m)], []).ShouldBeFalse("they get what they ordered");
        Move(order, Far);

        OrderLine line = order.Lines.ShouldHaveSingleItem();
        (line.Location, line.Quantity, line.OrderedQuantity).ShouldBe((Far, 3m, 3m));
        order.Total.ShouldBe(Money.Of(7.50m, "EUR"));
        OrderAmendedDomainEvent amended = order.DomainEvents.ShouldHaveSingleItem()
            .ShouldBeOfType<OrderAmendedDomainEvent>();
        amended.Revision.ShouldBe(1);
        amended.Lines.ShouldHaveSingleItem().Location.ShouldBe(Far);
    }

    [Fact]
    public void A_line_moved_to_where_it_is_changes_nothing()
    {
        Order order = AnOrder();

        Move(order, Near);

        order.Revision.ShouldBe(0);
        order.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_line_moves_with_its_quantity_and_is_held_to_its_bound()
    {
        Order order = AnOrder();

        Should.Throw<DomainException>(() => Move(order, Far, 4m));
        order.Lines[0].Location.ShouldBe(Near, "the amendment is refused whole");
        Move(order, Far, 2m);

        (order.Lines[0].Location, order.Lines[0].Quantity).ShouldBe((Far, 2m));
        order.Revision.ShouldBe(1);
    }

    [Fact]
    public void A_line_that_holds_nothing_before_or_after_does_not_move()
    {
        Order order = AnOrder(withMilk: true);

        Should.Throw<DomainException>(() => Move(order, Far, 0m));
        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 0m)], Now);
        Should.Throw<DomainException>(() => Move(order, Far, 1m));

        // Where it is, a line at nothing may still be named.
        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 0m)], Now, moves: [(order.Lines[0].Id, Near)]);
        Should.Throw<DomainException>(() =>
            order.Amend(Guid.CreateVersion7(), [], Now, moves: [(OrderLineId.New(), Far)]));
    }

    [Fact]
    public void A_line_whose_order_says_no_location_takes_the_one_it_moves_to()
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)],
            "EUR",
            [],
            Now);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);

        Move(order, Far);

        order.Lines[0].Location.ShouldBe(Far);
    }

    [Fact]
    public void A_move_forgets_the_batches_the_line_was_said_to_come_from()
    {
        Order order = AnOrder();
        order.SetBatches(order.Lines[0].Id, [new LineBatch("L-1", 3m)]);

        Move(order, Far);

        order.Lines[0].Batches.ShouldBeEmpty("they are at the place it left");
    }

    [Fact]
    public void A_move_beside_a_product_the_customer_is_asked_about_waits_for_their_answer()
    {
        Order order = AnOrder(SubstitutionPolicy.Ask, withMilk: true);
        var proposal = Guid.CreateVersion7();
        OrderAddition oatMilk = new(ProductId.New(), UnitsOfMeasure.Piece, 1m, Money.Of(1m, "EUR"), order.Lines[1].Id);

        order.Propose(
            proposal,
            [(order.Lines[0].Id, 3m)],
            Now,
            TimeSpan.FromMinutes(5),
            [oatMilk],
            moves: [(order.Lines[0].Id, Far)]);
        order.Lines[0].Location.ShouldBe(Near);
        order.AcceptProposal(new ProposalId(proposal), Now, TimeSpan.FromMinutes(5));

        order.Lines.Select(l => l.Location).ShouldBe([Far, Near, Near]);
    }

    [Fact]
    public void A_line_Inventory_could_not_move_goes_back_at_the_next_revision()
    {
        Order order = AnOrder();
        Move(order, Far);
        order.ClearDomainEvents();

        order.ReturnMoved(1, [(order.Lines[0].ProductId, Far, Near)], Now.AddMinutes(1));

        order.Lines[0].Location.ShouldBe(Near);
        OrderAmendedDomainEvent amended = order.DomainEvents.ShouldHaveSingleItem()
            .ShouldBeOfType<OrderAmendedDomainEvent>();
        (amended.Revision, amended.OccurredAt).ShouldBe((2, Now.AddMinutes(1)));
        amended.Lines.ShouldHaveSingleItem().Location.ShouldBe(Near);
    }

    [Fact]
    public void A_line_that_has_since_moved_or_left_the_order_is_not_put_back()
    {
        Order order = AnOrder(withMilk: true);
        ProductId bread = order.Lines[0].ProductId;
        LocationId third = new(Guid.CreateVersion7());
        Move(order, Far);
        Move(order, third);

        order.ReturnMoved(1, [(bread, Far, Near)], Now);
        order.Lines[0].Location.ShouldBe(third, "Inventory's answer is about an earlier amendment");

        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 0m)], Now);
        order.ReturnMoved(3, [(bread, third, Near), (ProductId.New(), Far, Near)], Now);

        order.Revision.ShouldBe(3);
    }

    [Fact]
    public void An_answer_to_an_earlier_revision_does_not_undo_a_move_that_is_asked_for_again()
    {
        Order order = AnOrder();
        Move(order, Far);
        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 2m)], Now);

        order.ReturnMoved(1, [(order.Lines[0].ProductId, Far, Near)], Now);
        (order.Lines[0].Location, order.Revision).ShouldBe((Far, 2), "two may be free there where three were not");

        order.ReturnMoved(2, [(order.Lines[0].ProductId, Far, Near)], Now);
        (order.Lines[0].Location, order.Revision).ShouldBe((Near, 3));
    }

    [Fact]
    public void A_line_is_put_back_while_the_customer_is_asked_and_leaves_the_proposal_open()
    {
        Order order = AnOrder(SubstitutionPolicy.Ask);
        Move(order, Far);
        order.Propose(Guid.CreateVersion7(), [(order.Lines[0].Id, 4m)], Now, TimeSpan.FromMinutes(5), null, true);

        order.ReturnMoved(1, [(order.Lines[0].ProductId, Far, Near)], Now);

        order.OpenProposal.ShouldNotBeNull();
        order.Lines[0].Location.ShouldBe(Near);
        order.AcceptProposal(order.OpenProposal!.Id, Now, TimeSpan.FromMinutes(5));
        order.Lines[0].Location.ShouldBe(Near, "the proposal moves no line, so it does not take it there again");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_addition_still_asked_about_goes_back_with_the_line_it_was_to_be_taken_beside(bool replaces)
    {
        Order order = AnOrder(SubstitutionPolicy.Ask);
        Move(order, Far);
        OrderAddition milk = new(
            ProductId.New(),
            UnitsOfMeasure.Piece,
            1m,
            Money.Of(1m, "EUR"),
            replaces ? order.Lines[0].Id : null);
        order.Propose(
            Guid.CreateVersion7(),
            replaces ? [] : [(order.Lines[0].Id, 2m)],
            Now,
            TimeSpan.FromMinutes(5),
            [milk],
            true);

        order.ReturnMoved(1, [(order.Lines[0].ProductId, Far, Near)], Now);
        order.AcceptProposal(order.OpenProposal!.Id, Now, TimeSpan.FromMinutes(5));

        order.Lines.Select(l => l.Location).ShouldBe([Near, Near]);
    }

    [Fact]
    public void An_addition_stays_where_the_order_is_still_filled_from()
    {
        Order order = AnOrder(SubstitutionPolicy.Ask, withMilk: true);
        order.Amend(
            Guid.CreateVersion7(),
            [],
            Now,
            moves: [(order.Lines[0].Id, Far), (order.Lines[1].Id, Far)]);
        OrderAddition tea = new(ProductId.New(), UnitsOfMeasure.Piece, 1m, Money.Of(1m, "EUR"), Location: Far);
        order.Propose(Guid.CreateVersion7(), [(order.Lines[0].Id, 2m)], Now, TimeSpan.FromMinutes(5), [tea], true);

        order.ReturnMoved(1, [(order.Lines[0].ProductId, Far, Near)], Now);
        order.AcceptProposal(order.OpenProposal!.Id, Now, TimeSpan.FromMinutes(5));

        order.Lines.Select(l => l.Location).ShouldBe([Near, Far, Far]);
    }
}

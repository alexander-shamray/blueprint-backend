using Common.Domain;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Reservations.Events;
using Inventory.Domain.Stock;
using Inventory.Domain.Stock.Events;
using Shouldly;
using Xunit;

namespace Inventory.Domain.Tests;

/// <summary>ADR-320: a held reservation follows an amendment's revisions forward, and nothing else does.</summary>
public class ReservationAmendmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private static readonly ProductId A = new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"));
    private static readonly ProductId B = new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002"));
    private static readonly ProductId C = new(Guid.Parse("cccccccc-0000-0000-0000-000000000004"));
    private static readonly LocationId Here = new(Guid.Parse("dddddddd-0000-0000-0000-000000000003"));
    private static readonly LocationId There = new(Guid.Parse("eeeeeeee-0000-0000-0000-000000000005"));

    private static Reservation Held()
    {
        Reservation reservation = Reservation.Reserve(
            OrderId.New(),
            [new(B, 1, There), new(A, 2, Here)],
            [new(A, 8, Here, 8, Now), new(B, 0, There, 0, Now)],
            Now);
        reservation.ClearDomainEvents();
        return reservation;
    }

    [Fact]
    public void A_held_reservation_admits_only_a_revision_it_has_not_passed()
    {
        Reservation reservation = Held();

        reservation.Admits(0).ShouldBeFalse("zero is the placement, which the reserve already holds");
        reservation.Admits(1).ShouldBeTrue();

        reservation.Amend(2, [new(A, 1.5m, Here), new(B, 1, There)], [], [], Now);

        reservation.Revision.ShouldBe(2);
        reservation.Admits(2).ShouldBeFalse();
        reservation.Admits(1).ShouldBeFalse("a stale revision would undo a later one");
        reservation.Admits(3).ShouldBeTrue();
    }

    [Theory]
    [InlineData(ReservationStatus.Failed)]
    [InlineData(ReservationStatus.Released)]
    [InlineData(ReservationStatus.Fulfilled)]
    public void Nothing_but_a_held_reservation_admits_an_amendment(ReservationStatus status)
    {
        Reservation reservation = Reservation.Rehydrate(OrderId.New(), status, [new(A, 2, Here)]);

        reservation.Admits(1).ShouldBeFalse();
        Should.Throw<DomainException>(() => reservation.Amend(1, [new(A, 1, Here)], [], [], Now));
        Should.Throw<DomainException>(() => reservation.Wanted([new(A, 1)]));
    }

    [Fact]
    public void Wanted_moves_a_named_product_where_it_is_held_and_keeps_an_unnamed_one()
    {
        Reservation reservation = Held();

        IReadOnlyList<ReservationLine> wanted = reservation.Wanted([new(B, 0)]);

        wanted.ShouldBe([new(B, 0, There), new(A, 2, Here)], ignoreOrder: true);
    }

    [Fact]
    public void Wanted_puts_a_product_the_reservation_lacks_where_its_lowest_product_is_held()
    {
        Reservation reservation = Held();

        IReadOnlyList<ReservationLine> wanted = reservation.Wanted([new(C, 0.25m)]);

        wanted.ShouldContain(new ReservationLine(C, 0.25m, Here), "A sorts below B, and A is held here");
        wanted.Count.ShouldBe(3);
    }

    [Fact]
    public void Wanted_puts_a_product_the_reservation_lacks_where_the_amendment_names()
    {
        IReadOnlyList<ReservationLine> wanted = Held().Wanted([new(C, 0.25m, There)]);

        wanted.ShouldContain(new ReservationLine(C, 0.25m, There));
    }

    [Fact]
    public void Wanted_settles_a_new_product_by_its_own_location_and_no_other()
    {
        Reservation reservation = Reservation.Rehydrate(
            OrderId.New(),
            ReservationStatus.Reserved,
            [new(A, 2, Here, Settled: true), new(B, 1, There)]);

        reservation.Wanted([new(C, 1, There)]).ShouldContain(new ReservationLine(C, 1, There));
        reservation.Wanted([new(C, 1, Here)]).ShouldContain(new ReservationLine(C, 1, Here, Settled: true));
    }

    [Fact]
    public void Wanted_puts_a_product_at_the_location_named_whether_or_not_any_of_it_is_held()
    {
        Reservation reservation = Reservation.Rehydrate(
            OrderId.New(),
            ReservationStatus.Reserved,
            [new(A, 0, Here), new(B, 1, There)]);

        reservation.Wanted([new(A, 1, There), new(B, 2, Here)]).ShouldBe([new(A, 1, There), new(B, 2, Here)]);
        reservation.Wanted([new(B, 0, Here)]).ShouldContain(
            new ReservationLine(B, 0, There),
            "nothing is taken anywhere, so what is held goes back where it was");
    }

    [Fact]
    public void Wanted_leaves_a_line_where_its_sale_or_the_orders_sale_there_is_settled()
    {
        Reservation reservation = Reservation.Rehydrate(
            OrderId.New(),
            ReservationStatus.Reserved,
            [new(A, 2, Here, Settled: true), new(B, 1, There)]);

        reservation.Wanted([new(A, 2, There), new(B, 1, Here)]).ShouldBe(
            [new(A, 2, Here, Settled: true), new(B, 1, There)],
            "one location's figures count the sale already, and would count it twice or not at all (ADR-332)");
    }

    [Fact]
    public void A_line_held_elsewhere_than_the_amendment_asked_is_said_to_be()
    {
        Reservation reservation = Held();

        reservation.Amend(
            1,
            [new(A, 2, Here), new(B, 1, There)],
            [],
            [],
            Now,
            asked: [new(A, 2, There), new(B, 1, There)]);

        StockMoveFailedDomainEvent raised =
            reservation.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<StockMoveFailedDomainEvent>();
        (raised.OrderId, raised.Revision, raised.OccurredAt).ShouldBe((reservation.Id, 1, Now));
        raised.Lines.ShouldBe([new UnmovedLine(A, There, Here)]);
    }

    [Fact]
    public void An_amendment_held_as_asked_or_that_names_no_location_or_nothing_says_nothing()
    {
        Reservation reservation = Held();

        reservation.Amend(1, [new(A, 2, There), new(B, 0, There)], [], [], Now, asked: [new(A, 2, There)]);
        reservation.Amend(
            2,
            [new(A, 1, There), new(B, 0, There)],
            [],
            [],
            Now,
            asked: [new(A, 1), new(B, 0, Here)]);

        reservation.DomainEvents.ShouldBeEmpty();
        reservation.Lines.ShouldContain(new ReservationLine(A, 1, There));
    }

    [Fact]
    public void Wanted_opens_a_settled_line_holding_nothing_that_is_put_back_from_elsewhere()
    {
        Reservation reservation = Reservation.Rehydrate(
            OrderId.New(),
            ReservationStatus.Reserved,
            [new(A, 0, Here, Settled: true), new(B, 1, There)]);

        reservation.Wanted([new(A, 1, There)]).ShouldContain(
            new ReservationLine(A, 1, There),
            "the figures there have not counted this sale");
        reservation.Wanted([new(A, 1, Here)]).ShouldContain(new ReservationLine(A, 1, Here, Settled: true));
    }

    [Fact]
    public void Wanted_puts_a_new_product_settled_where_the_order_is_settled()
    {
        Reservation reservation = Reservation.Rehydrate(
            OrderId.New(),
            ReservationStatus.Reserved,
            [new(A, 2, Here, Settled: true), new(B, 1, There)]);

        IReadOnlyList<ReservationLine> wanted = reservation.Wanted([new(A, 1), new(C, 0.25m)]);

        wanted.ShouldBe(
            [new(A, 1, Here, Settled: true), new(B, 1, There), new(C, 0.25m, Here, Settled: true)],
            "no later read settles the order there again (ADR-332)");
    }

    [Fact]
    public void Wanted_leaves_out_a_product_the_reservation_lacks_when_it_is_named_at_zero()
    {
        Reservation reservation = Held();

        IReadOnlyList<ReservationLine> wanted = reservation.Wanted([new(C, 0)]);

        wanted.ShouldNotContain(
            l => l.ProductId == C,
            "a line at nothing with no stock row would fail every despatch and release after it");
        wanted.Count.ShouldBe(2);
    }

    [Fact]
    public void Amend_holds_the_moved_lines_raises_every_level_and_keeps_a_zeroed_line()
    {
        Reservation reservation = Held();

        reservation.Amend(1, [new(A, 0, Here), new(B, 1, There)], [], [new(A, 10, Here, 10, Now.AddTicks(1))], Now);

        reservation.Lines.ShouldBe([new(B, 1, There), new(A, 0, Here)], ignoreOrder: true);
        reservation.Shortfalls.ShouldBeEmpty();
        reservation.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<StockLevelChangedDomainEvent>()
            .Available.ShouldBe(10);
    }

    [Fact]
    public void A_line_the_ledger_could_not_cover_is_recorded_and_raised_once_for_the_revision()
    {
        Reservation reservation = Held();

        reservation.Amend(
            1,
            [new(A, 2.5m, Here), new(B, 1, There)],
            [new(A, 0.75m, Here)],
            [new(A, 0, Here, 0, Now.AddTicks(1))],
            Now);

        reservation.Shortfalls.ShouldBe([new ReservationShortfall(1, A, 0.75m)]);
        AmendmentShortfallDomainEvent raised =
            reservation.DomainEvents.OfType<AmendmentShortfallDomainEvent>().ShouldHaveSingleItem();
        raised.Revision.ShouldBe(1);
        raised.OrderId.ShouldBe(reservation.Id);
    }

    [Fact]
    public void Amend_refuses_a_negative_line_one_held_nowhere_and_a_shortfall_of_nothing()
    {
        Should.Throw<DomainException>(() => Held().Amend(1, [new(A, -1, Here)], [], [], Now));
        Should.Throw<DomainException>(() => Held().Amend(1, [new(A, 1, null)], [], [], Now));
        Should.Throw<DomainException>(() => Held().Amend(1, [new(A, 1.0001m, Here)], [], [], Now));
        Should.Throw<DomainException>(() => Held().Amend(1, [new(A, 1, Here)], [new(A, 0, Here)], [], Now));
    }
}

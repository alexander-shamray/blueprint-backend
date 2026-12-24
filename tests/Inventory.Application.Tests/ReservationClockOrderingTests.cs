using Inventory.Application.Reservations;
using Inventory.Application.Reservations.Amend;
using Inventory.Application.Reservations.Fulfil;
using Inventory.Application.Reservations.ReleaseStock;
using Inventory.Application.Reservations.ReserveStock;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Reservations.Events;
using Inventory.Domain.Stock;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace Inventory.Application.Tests;

/// <summary>Handlers stamp from a clock read after <c>GetForUpdateAsync</c>, never before the lock.</summary>
public sealed class ReservationClockOrderingTests
{
    private static readonly DateTimeOffset BeforeLock = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan WaitBehindLock = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task ReleaseStock_stamps_the_instant_taken_after_the_lock()
    {
        var clock = new LockAdvancingClock(BeforeLock, WaitBehindLock);
        var order = OrderId.New();
        var reserved = Reservation.Reserve(order, Held(), [], BeforeLock);
        var repository = new FakeReservationRepository(reserved, clock);
        var handler = new ReleaseStockHandler(repository, new FakeStockLedger(), clock);

        await handler.HandleAsync(new ReleaseStockCommand(order.Value, CommandOrigin.User), CancellationToken.None);

        StockReleasedDomainEvent released = reserved.DomainEvents.OfType<StockReleasedDomainEvent>().Last();
        released.OccurredAt.ShouldBe(BeforeLock + WaitBehindLock);
    }

    [Fact]
    public async Task ReserveStock_stamps_the_instant_taken_after_the_lock()
    {
        var clock = new LockAdvancingClock(BeforeLock, WaitBehindLock);
        var order = OrderId.New();
        var existing = Reservation.Reserve(order, Held(), [], BeforeLock);
        var repository = new FakeReservationRepository(existing, clock);
        var handler = new ReserveStockHandler(repository, new FakeStockLedger(), clock);

        await handler.HandleAsync(
            new ReserveStockCommand(order.Value, [new ReservationLine(ProductId.New(), 1)]),
            CancellationToken.None);

        StockReservedDomainEvent answered = existing.DomainEvents.OfType<StockReservedDomainEvent>().Last();
        answered.OccurredAt.ShouldBe(BeforeLock + WaitBehindLock);
    }

    [Fact]
    public async Task Fulfilment_stamps_the_instant_taken_after_the_lock()
    {
        var clock = new LockAdvancingClock(BeforeLock, WaitBehindLock);
        var order = OrderId.New();
        Reservation held = Reservation.Reserve(order, Held(), [], BeforeLock);
        var repository = new FakeReservationRepository(held, clock);
        var handler = new FulfilReservationHandler(
            repository,
            new FakeStockLedger(),
            clock,
            NullLogger<FulfilReservationHandler>.Instance);

        await handler.HandleAsync(new FulfilReservationCommand(order.Value), CancellationToken.None);

        held.UpdatedAt.ShouldBe(BeforeLock + WaitBehindLock);
    }

    [Fact]
    public async Task An_unreserved_despatch_stamps_the_instant_taken_after_the_lock()
    {
        var clock = new LockAdvancingClock(BeforeLock, WaitBehindLock);
        var order = OrderId.New();
        Reservation released = Reservation.Reserve(order, Held(), [], BeforeLock);
        released.Release([], BeforeLock);
        var repository = new FakeReservationRepository(released, clock);
        var handler = new FulfilReservationHandler(
            repository,
            new FakeStockLedger(),
            clock,
            NullLogger<FulfilReservationHandler>.Instance);

        await handler.HandleAsync(new FulfilReservationCommand(order.Value), CancellationToken.None);

        released.DespatchedUnreservedAt.ShouldBe(BeforeLock + WaitBehindLock);
    }

    [Fact]
    public async Task An_amendment_stamps_the_instant_taken_after_the_lock()
    {
        var clock = new LockAdvancingClock(BeforeLock, WaitBehindLock);
        var order = OrderId.New();
        ReservationLine[] lines = Held();
        Reservation held = Reservation.Reserve(order, lines, [], BeforeLock);
        var repository = new FakeReservationRepository(held, clock);
        var handler = new AmendReservationHandler(repository, new FakeStockLedger(), clock);

        await handler.HandleAsync(
            new AmendReservationCommand(order.Value, 1, [lines[0] with { Quantity = 0.5m, LocationId = null }]),
            CancellationToken.None);

        held.UpdatedAt.ShouldBe(BeforeLock + WaitBehindLock);
        held.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(0.5m);
    }

    [Fact]
    public async Task An_amendment_at_a_passed_revision_never_reaches_the_ledger()
    {
        var clock = new LockAdvancingClock(BeforeLock, WaitBehindLock);
        var order = OrderId.New();
        ReservationLine[] lines = Held();
        Reservation held = Reservation.Reserve(order, lines, [], BeforeLock);
        held.Amend(2, lines, [], [], BeforeLock);
        var ledger = new FakeStockLedger();
        var handler = new AmendReservationHandler(new FakeReservationRepository(held, clock), ledger, clock);

        await handler.HandleAsync(
            new AmendReservationCommand(order.Value, 1, [lines[0] with { Quantity = 0.5m, LocationId = null }]),
            CancellationToken.None);

        ledger.Moves.ShouldBe(0, "a stale revision would undo the later one");
        held.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(1);
    }

    [Fact]
    public async Task An_amendment_naming_a_location_that_does_not_exist_asks_the_ledger_for_none_and_says_so()
    {
        var clock = new LockAdvancingClock(BeforeLock, WaitBehindLock);
        var order = OrderId.New();
        ReservationLine[] lines = Held();
        Reservation held = Reservation.Reserve(order, lines, [], BeforeLock);
        var added = ProductId.New();
        var nowhere = LocationId.New();
        var ledger = new FakeStockLedger { Missing = nowhere };
        var handler = new AmendReservationHandler(new FakeReservationRepository(held, clock), ledger, clock);

        await handler.HandleAsync(
            new AmendReservationCommand(
                order.Value,
                1,
                [lines[0] with { LocationId = nowhere }, new ReservationLine(added, 1, nowhere)]),
            CancellationToken.None);

        LocationId home = lines[0].LocationId!.Value;
        held.Lines.ShouldBe([lines[0], new ReservationLine(added, 1, home)]);
        held.DomainEvents.OfType<StockMoveFailedDomainEvent>().ShouldHaveSingleItem()
            .Lines.ShouldBe(
                [new UnmovedLine(lines[0].ProductId, nowhere, home), new UnmovedLine(added, nowhere, home)],
                ignoreOrder: true);
    }

    /// <summary>Advances by <c>wait</c> only when the lock read asks, standing in for a queued writer.</summary>
    private sealed class LockAdvancingClock(DateTimeOffset start, TimeSpan wait) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void AdvanceAsIfWaitedForTheLock() => _now += wait;
    }

    private sealed class FakeReservationRepository(Reservation? existing, LockAdvancingClock clock)
        : IReservationRepository
    {
        public Task<Reservation?> GetForUpdateAsync(OrderId id, CancellationToken ct)
        {
            clock.AdvanceAsIfWaitedForTheLock();
            return Task.FromResult(existing);
        }

        public void Add(Reservation reservation)
        {
        }
    }

    private static ReservationLine[] Held() => [new ReservationLine(ProductId.New(), 1, LocationId.New())];

    private sealed class FakeStockLedger : IStockLedger
    {
        public Task<LedgerOutcome> TryTakeAsync(IReadOnlyList<ReservationLine> lines, CancellationToken ct) =>
            Task.FromResult(new LedgerOutcome([], [], []));

        public Task<IReadOnlyList<ReservedLevel>> GiveBackAsync(
            IReadOnlyList<ReservationLine> lines,
            CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReservedLevel>>([]);

        public int Moves { get; private set; }

        public LocationId? Missing { get; init; }

        public Task<MoveOutcome> MoveAsync(
            IReadOnlyList<ReservationLine> held,
            IReadOnlyList<ReservationLine> wanted,
            CancellationToken ct)
        {
            Moves++;
            return Task.FromResult(new MoveOutcome(wanted, [], []));
        }

        public Task<IReadOnlyList<ReservationLine>> FulfilAsync(
            IReadOnlyList<ReservationLine> lines,
            CancellationToken ct) =>
            Task.FromResult(lines);

        public Task CloseAsync(LocationId location, CancellationToken ct) => Task.CompletedTask;

        public Task<ReservedLevel?> SetOnHandAsync(
            LocationId location,
            ProductId product,
            decimal onHand,
            CancellationToken ct) =>
            Task.FromResult<ReservedLevel?>(null);

        public Task<StockSource?> HoldAsync(LocationId location, CancellationToken ct) =>
            Task.FromResult<StockSource?>(location == Missing ? null : StockSource.Local);

        public Task<bool?> SetEnabledAsync(LocationId location, bool enabled, CancellationToken ct) =>
            Task.FromResult<bool?>(enabled);

        public Task<IReadOnlyList<ReservedLevel>> RelevelAsync(LocationId location, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReservedLevel>>([]);

        public Task<SweepOutcome?> SweepExpiredAsync(int limit, CancellationToken ct) =>
            Task.FromResult<SweepOutcome?>(new SweepOutcome([], Filled: false));

        public Task<ImportOutcome> ImportAsync(ImportPage page, CancellationToken ct) =>
            Task.FromResult(new ImportOutcome(StockSource.External, [], []));
    }
}

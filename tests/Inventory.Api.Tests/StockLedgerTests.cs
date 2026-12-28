using Inventory.Application.Reservations;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;
using Inventory.Infrastructure.Persistence;
using Inventory.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Inventory.Api.Tests;

[Collection(nameof(IntegrationCollection))]
public sealed class StockLedgerTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly LocationId First = new(StockRows.FirstLocation);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<T> InTransaction<T>(Func<IStockLedger, Task<T>> act, bool commit = true)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        InventoryDbContext db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        IStockLedger ledger = scope.ServiceProvider.GetRequiredService<IStockLedger>();
        await using IDbContextTransaction tx =
            await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        T result = await act(ledger);
        if (commit)
            await tx.CommitAsync(TestContext.Current.CancellationToken);
        return result;
    }

    private Task Seed(Guid product, decimal available, decimal reserved = 0, int ageMinutes = 0) =>
        StockRows.SeedAsync(
            fixture,
            product,
            available,
            reserved,
            updatedAt: DateTimeOffset.UtcNow.AddMinutes(-ageMinutes));

    private Task<decimal> Available(Guid product) => StockRows.AvailableAsync(fixture, product);

    private Task<decimal> Committed(Guid product) => StockRows.CommittedAsync(fixture, product);

    private Task<decimal> CommittedAt(Guid location, Guid product) =>
        fixture.ScalarAsync<decimal>(
            "SELECT Value = Committed FROM inventory.LocationStocks WHERE LocationId = {0} AND ProductId = {1}",
            location,
            product);

    private Task<decimal> OnHandOf(Guid product, string batch) =>
        fixture.ScalarAsync<decimal>(
            "SELECT Value = OnHand FROM inventory.StockBatches WHERE ProductId = {0} AND BatchCode = {1}",
            product,
            batch);

    private async Task<Guid> LocationAsync(string code, int rank, bool enabled = true)
    {
        var id = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            "INSERT INTO inventory.Locations (Id, Code, Name, Rank, Enabled) VALUES ({0}, {1}, {1}, {2}, {3})",
            id,
            code,
            rank,
            enabled);
        return id;
    }

    private static ReservationLine Held(Guid product, decimal quantity) => new(new ProductId(product), quantity, First);

    [Fact]
    public async Task Taking_every_line_commits_it_at_the_first_location_and_returns_the_levels_left()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        // An hour old, so a stamp that only steps past the row's own is told apart from the statement's instant.
        await Seed(a, 5, ageMinutes: 60);
        await Seed(b, 1, ageMinutes: 60);
        DateTimeOffset before = await fixture.ScalarAsync<DateTimeOffset>("SELECT Value = SYSDATETIMEOFFSET()");

        LedgerOutcome outcome = await InTransaction(l =>
            l.TryTakeAsync(
                [new(new ProductId(b), 1), new(new ProductId(a), 2)],
                TestContext.Current.CancellationToken));

        outcome.Unavailable.ShouldBeEmpty();
        outcome.Lines.Select(l => (l.ProductId.Value, l.LocationId)).ShouldBe([(b, First), (a, First)]);
        outcome.Levels
            .Select(l => (l.ProductId, l.Available))
            .ShouldBe([(new ProductId(a), 3m), (new ProductId(b), 0m)], ignoreOrder: true);
        outcome.Levels.ShouldAllBe(
            l => l.UpdatedAt >= before,
            "the instant is the statement's, stamped under the row lock");
        // Version-7 ids are not creation-ordered under Guid.CompareTo, so the ledger's own comparer is asserted.
        outcome.Levels
            .Select(l => l.ProductId.Value)
            .ShouldBe(
                outcome.Levels.Select(l => l.ProductId.Value).OrderBy(g => g),
                "in ProductId order, whatever order the lines came in");
        (await Available(a)).ShouldBe(3);
        (await Available(b)).ShouldBe(0);
        (await Committed(a)).ShouldBe(2);
    }

    [Fact]
    public async Task A_row_stamped_in_the_future_is_stamped_one_tick_later_and_never_earlier()
    {
        var a = Guid.CreateVersion7();
        DateTimeOffset future = DateTimeOffset.UtcNow.AddHours(1);
        await StockRows.SeedAsync(fixture, a, 5, updatedAt: future);

        LedgerOutcome outcome = await InTransaction(l =>
            l.TryTakeAsync([new(new ProductId(a), 1)], TestContext.Current.CancellationToken));

        outcome.Levels.ShouldHaveSingleItem().UpdatedAt.ShouldBe(
            future.AddTicks(1),
            "per-product monotonic: a clock behind the row's stamp does not move the stamp backwards");
        (await Available(a)).ShouldBe(4);
    }

    [Fact]
    public async Task A_short_line_rolls_every_take_back_and_names_every_short_product()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        var c = Guid.CreateVersion7();
        await Seed(a, 5);
        await Seed(b, 0);

        LedgerOutcome outcome = await InTransaction(l =>
            l.TryTakeAsync(
                [new(new ProductId(a), 2), new(new ProductId(b), 1), new(new ProductId(c), 1)],
                TestContext.Current.CancellationToken));

        outcome.Unavailable.Select(p => p.Value).ShouldBe(new[] { b, c }, ignoreOrder: true);
        outcome.Levels.ShouldBeEmpty();
        outcome.Lines.ShouldBeEmpty();
        (await Available(a)).ShouldBe(5, "the savepoint undid the first line's take");
        (await Committed(a)).ShouldBe(0);
    }

    [Fact]
    public async Task Two_takes_for_the_last_unit_leave_exactly_one_holding_it()
    {
        var a = Guid.CreateVersion7();
        await Seed(a, 1);
        ReservationLine[] line = [new(new ProductId(a), 1)];

        Task<LedgerOutcome> first = InTransaction(l => l.TryTakeAsync(line, TestContext.Current.CancellationToken));
        Task<LedgerOutcome> second = InTransaction(l => l.TryTakeAsync(line, TestContext.Current.CancellationToken));
        LedgerOutcome[] outcomes = await Task.WhenAll(first, second);

        outcomes.Count(o => o.Unavailable.Count == 0).ShouldBe(1, "§7.3's whole argument");
        (await Available(a)).ShouldBe(0);
    }

    [Fact]
    public async Task Unnamed_lines_go_whole_to_the_first_enabled_location_by_rank_that_has_them_all()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        Guid disabled = await LocationAsync("SHUT", rank: 0, enabled: false);
        Guid second = await LocationAsync("SECOND", rank: 1);
        Guid third = await LocationAsync("THIRD", rank: 2);
        await StockRows.SeedAsync(fixture, a, 9, location: disabled);
        await StockRows.SeedAsync(fixture, b, 9, location: disabled);
        await Seed(a, 5);
        await StockRows.SeedAsync(fixture, a, 5, location: second);
        await StockRows.SeedAsync(fixture, b, 1, location: second);
        await StockRows.SeedAsync(fixture, a, 2, location: third);
        await StockRows.SeedAsync(fixture, b, 2, location: third);

        LedgerOutcome outcome = await InTransaction(l =>
            l.TryTakeAsync(
                [new(new ProductId(a), 2), new(new ProductId(b), 2)],
                TestContext.Current.CancellationToken));

        outcome.Unavailable.ShouldBeEmpty();
        outcome.Lines.ShouldAllBe(
            l => l.LocationId == new LocationId(third),
            "the first location has no b and the second too little, and nothing splits across them");
        (await CommittedAt(second, a)).ShouldBe(0, "the second's take of a was rolled back with its attempt");
        (await CommittedAt(third, a)).ShouldBe(2);
        (await CommittedAt(third, b)).ShouldBe(2);
        (await Available(a)).ShouldBe(10, "the disabled location's nine count towards nothing");
        (await Available(b)).ShouldBe(1);
    }

    [Fact]
    public async Task With_no_location_holding_every_line_the_answer_is_the_first_locations_shortfall()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        Guid second = await LocationAsync("SECOND", rank: 1);
        await Seed(a, 1);
        await Seed(b, 5);
        await StockRows.SeedAsync(fixture, a, 5, location: second);

        LedgerOutcome outcome = await InTransaction(l =>
            l.TryTakeAsync(
                [new(new ProductId(a), 2), new(new ProductId(b), 2)],
                TestContext.Current.CancellationToken));

        outcome.Unavailable.ShouldBe([new ProductId(a)], "a is what the first location lacks; b it has");
        (await Committed(a)).ShouldBe(0);
        (await Committed(b)).ShouldBe(0);
    }

    [Fact]
    public async Task A_line_naming_a_location_is_taken_there_or_not_at_all()
    {
        var a = Guid.CreateVersion7();
        Guid second = await LocationAsync("SECOND", rank: 1);
        await Seed(a, 5);
        await StockRows.SeedAsync(fixture, a, 1, location: second);

        LedgerOutcome refused = await InTransaction(l =>
            l.TryTakeAsync(
                [new(new ProductId(a), 2, new LocationId(second))],
                TestContext.Current.CancellationToken));
        LedgerOutcome taken = await InTransaction(l =>
            l.TryTakeAsync(
                [new(new ProductId(a), 1, new LocationId(second))],
                TestContext.Current.CancellationToken));

        refused.Unavailable.ShouldBe([new ProductId(a)], "the first location's five are not looked at");
        taken.Lines.ShouldHaveSingleItem().LocationId.ShouldBe(new LocationId(second));
        (await CommittedAt(second, a)).ShouldBe(1);
        (await CommittedAt(StockRows.FirstLocation, a)).ShouldBe(0);
    }

    [Fact]
    public async Task A_disabled_location_takes_no_reservation_even_when_named()
    {
        var a = Guid.CreateVersion7();
        Guid shut = await LocationAsync("SHUT", rank: 1, enabled: false);
        await StockRows.SeedAsync(fixture, a, 5, location: shut);

        LedgerOutcome outcome = await InTransaction(l =>
            l.TryTakeAsync(
                [new(new ProductId(a), 1, new LocationId(shut))],
                TestContext.Current.CancellationToken));

        outcome.Unavailable.ShouldBe([new ProductId(a)]);
    }

    [Fact]
    public async Task A_batch_past_its_sellable_until_instant_is_neither_available_nor_taken()
    {
        var a = Guid.CreateVersion7();
        await StockRows.SeedAsync(fixture, a, 3, batch: "B-OLD", sellableUntil: DateTimeOffset.UtcNow.AddDays(-1));
        await StockRows.SeedAsync(fixture, a, 2, batch: "B-NEW", sellableUntil: DateTimeOffset.UtcNow.AddDays(30));

        LedgerOutcome refused = await InTransaction(l =>
            l.TryTakeAsync([new(new ProductId(a), 3)], TestContext.Current.CancellationToken));
        LedgerOutcome taken = await InTransaction(l =>
            l.TryTakeAsync([new(new ProductId(a), 2)], TestContext.Current.CancellationToken));

        refused.Unavailable.ShouldBe([new ProductId(a)], "three are on the shelf, two of them sellable");
        taken.Levels.ShouldHaveSingleItem().Available.ShouldBe(0);
    }

    [Fact]
    public async Task Giving_back_returns_the_commitment_at_the_lines_location_and_reports_the_levels()
    {
        var a = Guid.CreateVersion7();
        await Seed(a, 0, reserved: 2);

        IReadOnlyList<ReservedLevel> levels = await InTransaction(l =>
            l.GiveBackAsync([Held(a, 2)], TestContext.Current.CancellationToken));

        levels.ShouldHaveSingleItem().Available.ShouldBe(2);
        (await Committed(a)).ShouldBe(0);
    }

    [Fact]
    public async Task Giving_back_a_line_whose_row_is_gone_is_a_fault_not_a_release()
    {
        InvalidOperationException error = await Should.ThrowAsync<InvalidOperationException>(() => InTransaction(l =>
            l.GiveBackAsync([Held(Guid.CreateVersion7(), 1)], TestContext.Current.CancellationToken)));

        // Pinned so an unrelated EF InvalidOperationException under
        // EnableRetryOnFailure cannot satisfy this by type alone.
        error.Message.ShouldContain("held line and no stock row");
    }

    [Fact]
    public async Task The_ledger_refuses_to_run_outside_a_transaction()
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IStockLedger ledger = scope.ServiceProvider.GetRequiredService<IStockLedger>();

        InvalidOperationException error = await Should.ThrowAsync<InvalidOperationException>(() =>
            ledger.TryTakeAsync([new(ProductId.New(), 1)], TestContext.Current.CancellationToken));

        // Pinned for the same reason as above.
        error.Message.ShouldContain("inside the unit of work's transaction");
    }

    [Fact]
    public async Task Fulfilling_ends_the_commitment_and_lowers_on_hand_leaving_available_alone()
    {
        var a = Guid.CreateVersion7();
        await Seed(a, 3, reserved: 2);

        await InTransaction(async l =>
        {
            await l.FulfilAsync([Held(a, 2)], TestContext.Current.CancellationToken);
            return 0;
        });

        (await Available(a)).ShouldBe(3);
        (await Committed(a)).ShouldBe(0);
        (await StockRows.OnHandAsync(fixture, a)).ShouldBe(3);
    }

    [Fact]
    public async Task Fulfilling_draws_the_earliest_expiring_sellable_batch_first()
    {
        var a = Guid.CreateVersion7();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await StockRows.SeedAsync(fixture, a, 4, batch: "LATE", sellableUntil: now.AddDays(60));
        await StockRows.SeedAsync(fixture, a, 2, batch: "SOON", sellableUntil: now.AddDays(5));
        await StockRows.SeedAsync(fixture, a, 7, batch: "GONE", sellableUntil: now.AddDays(-1));
        await fixture.ExecuteAsync(
            "UPDATE inventory.StockBatches SET Expiry = DATEADD(day, 1, SellableUntil) WHERE ProductId = {0}",
            a);
        await fixture.ExecuteAsync("UPDATE inventory.LocationStocks SET Committed = 3 WHERE ProductId = {0}", a);

        await InTransaction(async l =>
        {
            await l.FulfilAsync([Held(a, 3)], TestContext.Current.CancellationToken);
            return 0;
        });

        (await OnHandOf(a, "SOON")).ShouldBe(0);
        (await OnHandOf(a, "LATE")).ShouldBe(3);
        (await OnHandOf(a, "GONE")).ShouldBe(7, "a batch past its sellable-until instant is drawn last");
    }

    [Fact]
    public async Task Fulfilling_more_than_is_committed_is_a_fault()
    {
        var a = Guid.CreateVersion7();
        await Seed(a, 3, reserved: 1);

        await Should.ThrowAsync<InvalidOperationException>(() => InTransaction(async l =>
        {
            await l.FulfilAsync([Held(a, 2)], TestContext.Current.CancellationToken);
            return 0;
        }));
    }

    [Fact]
    public async Task A_short_second_line_rolls_the_first_lines_fulfilment_back()
    {
        Guid[] ids = [Guid.CreateVersion7(), Guid.CreateVersion7()];
        Array.Sort(ids);
        Guid a = ids[0];
        Guid b = ids[1];
        await Seed(a, 3, reserved: 2);
        await Seed(b, 0, reserved: 0);

        InvalidOperationException error = await Should.ThrowAsync<InvalidOperationException>(() =>
            InTransaction(async l =>
            {
                await l.FulfilAsync([Held(a, 2), Held(b, 1)], TestContext.Current.CancellationToken);
                return 0;
            }));

        error.Message.ShouldContain(b.ToString());
        (await Committed(a)).ShouldBe(2);
    }

    [Fact]
    public async Task A_count_below_what_the_location_has_committed_is_refused_and_writes_nothing()
    {
        var a = Guid.CreateVersion7();
        await Seed(a, 1, reserved: 3);

        ReservedLevel? level = await InTransaction(l =>
            l.SetOnHandAsync(First, new ProductId(a), 2, TestContext.Current.CancellationToken));

        level.ShouldBeNull();
        (await StockRows.OnHandAsync(fixture, a)).ShouldBe(4);
    }

    [Fact]
    public async Task A_count_replaces_the_batches_an_import_left_at_the_location_and_no_other_locations()
    {
        var a = Guid.CreateVersion7();
        Guid other = await LocationAsync("OTHER", rank: 1);
        await Seed(a, 3);
        await StockRows.SeedAsync(fixture, a, 15, batch: "LOT-1");
        await StockRows.SeedAsync(fixture, a, 2, location: other, batch: "LOT-1");

        ReservedLevel? level = await InTransaction(l =>
            l.SetOnHandAsync(First, new ProductId(a), 12, TestContext.Current.CancellationToken));

        level.ShouldNotBeNull().LocationAvailable.ShouldBe(12, "the count is of everything on the shelf (ADR-318)");
        level.Available.ShouldBe(14);
        (await OnHandOf(a, "")).ShouldBe(12);
    }

    [Fact]
    public async Task A_count_at_a_second_location_adds_to_the_product_only_once_that_location_is_enabled()
    {
        var a = Guid.CreateVersion7();
        Guid shut = await LocationAsync("SHUT", rank: 1, enabled: false);
        await Seed(a, 2);

        ReservedLevel? level = await InTransaction(l =>
            l.SetOnHandAsync(new LocationId(shut), new ProductId(a), 5, TestContext.Current.CancellationToken));
        await fixture.ExecuteAsync("UPDATE inventory.Locations SET Enabled = 1 WHERE Id = {0}", shut);
        ReservedLevel? enabled = await InTransaction(l =>
            l.SetOnHandAsync(new LocationId(shut), new ProductId(a), 6, TestContext.Current.CancellationToken));

        level.ShouldNotBeNull().Available.ShouldBe(2);
        level.LocationId.ShouldBe(new LocationId(shut));
        level.LocationAvailable.ShouldBe(0, "a location's part of the level is nothing while it is disabled");
        enabled.ShouldNotBeNull().Available.ShouldBe(8);
        enabled.LocationAvailable.ShouldBe(6);
        enabled.UpdatedAt.ShouldBeGreaterThan(level.UpdatedAt);
    }

    [Fact]
    public async Task A_count_at_a_location_waits_while_its_flag_is_being_set()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid shut = await LocationAsync("SHUT", rank: 1, enabled: false);

        await using AsyncServiceScope setting = fixture.Factory.Services.CreateAsyncScope();
        await using IDbContextTransaction held = await setting.ServiceProvider
            .GetRequiredService<InventoryDbContext>()
            .Database.BeginTransactionAsync(ct);
        (await setting.ServiceProvider
                .GetRequiredService<IStockLedger>()
                .SetEnabledAsync(new LocationId(shut), true, ct))
            .ShouldBe(false);

        await using AsyncServiceScope counting = fixture.Factory.Services.CreateAsyncScope();
        InventoryDbContext db = counting.ServiceProvider.GetRequiredService<InventoryDbContext>();
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SET LOCK_TIMEOUT 500;", ct);
        SqlException refused = await Should.ThrowAsync<SqlException>(() =>
            counting.ServiceProvider
                .GetRequiredService<IStockLedger>()
                .SetOnHandAsync(new LocationId(shut), new ProductId(Guid.CreateVersion7()), 5, ct));

        refused.Number.ShouldBe(1222, "the count's hold waits on the flag's write, so no row is added meanwhile");
    }

    [Fact]
    public async Task A_first_count_makes_the_products_rows_with_no_batch()
    {
        var a = Guid.CreateVersion7();

        ReservedLevel? level = await InTransaction(l =>
            l.SetOnHandAsync(First, new ProductId(a), 4, TestContext.Current.CancellationToken));

        level.ShouldNotBeNull().Available.ShouldBe(4);
        (await OnHandOf(a, "")).ShouldBe(4);
        (await fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM inventory.StockBatches WHERE ProductId = {0}",
                a))
            .ShouldBe(1);
    }

    [Fact]
    public async Task A_move_gives_back_a_decrease_takes_an_increase_and_leaves_an_unmoved_line_alone()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        var c = Guid.CreateVersion7();
        await Seed(a, 3, reserved: 2);
        await Seed(b, 3, reserved: 1);
        await Seed(c, 3, reserved: 1);

        MoveOutcome outcome = await InTransaction(l =>
            l.MoveAsync(
                [Held(a, 2), Held(b, 1), Held(c, 1)],
                [Held(a, 0.5m), Held(b, 2.25m), Held(c, 1)],
                TestContext.Current.CancellationToken));

        outcome.Lines.ShouldBe([Held(a, 0.5m), Held(b, 2.25m), Held(c, 1)]);
        outcome.Shortfalls.ShouldBeEmpty();
        outcome.Levels
            .Select(l => (l.ProductId.Value, l.Available))
            .ShouldBe([(a, 4.5m), (b, 1.75m)], ignoreOrder: true, "a line that did not move has no new level");
        (await Committed(a)).ShouldBe(0.5m);
        (await Committed(b)).ShouldBe(2.25m);
        (await Committed(c)).ShouldBe(1);
    }

    [Fact]
    public async Task An_increase_the_location_cannot_cover_takes_what_is_free_and_reports_the_rest()
    {
        var a = Guid.CreateVersion7();
        await Seed(a, 0.4m, reserved: 2);

        MoveOutcome outcome = await InTransaction(l =>
            l.MoveAsync([Held(a, 2)], [Held(a, 3)], TestContext.Current.CancellationToken));

        outcome.Lines.ShouldBe([Held(a, 2.4m)], "the reservation holds what the ledger could commit");
        outcome.Shortfalls.ShouldBe([Held(a, 0.6m)]);
        outcome.Levels.ShouldHaveSingleItem().Available.ShouldBe(0);
        (await Committed(a)).ShouldBe(2.4m, "never more than the location sells, which its counts rely on");
    }

    [Fact]
    public async Task An_increase_at_a_location_already_short_takes_nothing_and_reports_all_of_it()
    {
        var a = Guid.CreateVersion7();
        await Seed(a, 0, reserved: 2);
        // A count behind the ledger's back leaves the location selling less than it has committed.
        await StockRows.SetOnHandAsync(fixture, a, 1);

        MoveOutcome outcome = await InTransaction(l =>
            l.MoveAsync([Held(a, 1)], [Held(a, 1.5m)], TestContext.Current.CancellationToken));

        outcome.Lines.ShouldBe([Held(a, 1)]);
        outcome.Shortfalls.ShouldBe([Held(a, 0.5m)]);
        (await Committed(a)).ShouldBe(2, "a negative free amount is not taken as a give-back");
    }

    [Fact]
    public async Task A_product_new_to_the_reservation_is_taken_where_it_is_asked_even_at_a_shut_location()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        Guid shut = await LocationAsync("SHUT-2", rank: 1, enabled: false);
        await Seed(a, 3, reserved: 1);
        await StockRows.SeedAsync(fixture, b, 1, location: shut);
        var placed = new ReservationLine(new ProductId(b), 2, new LocationId(shut));

        MoveOutcome outcome = await InTransaction(l =>
            l.MoveAsync([Held(a, 1)], [Held(a, 1), placed], TestContext.Current.CancellationToken));

        outcome.Lines.ShouldBe(
            [Held(a, 1), placed with { Quantity = 1 }],
            "the goods are packed, so a shut location does not stop the ledger following them");
        outcome.Shortfalls.ShouldBe([placed with { Quantity = 1 }]);
        (await CommittedAt(shut, b)).ShouldBe(1);
    }

    private static ReservationLine At(Guid location, Guid product, decimal quantity) =>
        new(new ProductId(product), quantity, new LocationId(location));

    [Fact]
    public async Task A_line_wanted_elsewhere_is_given_back_whole_and_taken_whole_with_a_level_for_each_place()
    {
        var a = Guid.CreateVersion7();
        Guid second = await LocationAsync("MOVE-TO", rank: 1);
        await Seed(a, 3, reserved: 2);
        await StockRows.SeedAsync(fixture, a, 5, location: second);

        MoveOutcome outcome = await InTransaction(l =>
            l.MoveAsync([Held(a, 2)], [At(second, a, 1.5m)], TestContext.Current.CancellationToken));

        outcome.Lines.ShouldBe([At(second, a, 1.5m)]);
        outcome.Shortfalls.ShouldBeEmpty();
        outcome.Levels
            .Select(l => (l.LocationId.Value, l.Available, l.LocationAvailable))
            .ShouldBe([(StockRows.FirstLocation, 8.5m, 5m), (second, 8.5m, 3.5m)]);
        (await CommittedAt(StockRows.FirstLocation, a)).ShouldBe(0);
        (await CommittedAt(second, a)).ShouldBe(1.5m);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(5, false)]
    [InlineData(0, true)]
    public async Task A_line_the_other_location_cannot_take_in_full_stays_where_it_is_held(
        int there,
        bool enabled)
    {
        var a = Guid.CreateVersion7();
        Guid second = await LocationAsync("MOVE-NO", rank: 1, enabled);
        await Seed(a, 3, reserved: 2);
        if (there > 0)
            await StockRows.SeedAsync(fixture, a, there, location: second);

        MoveOutcome outcome = await InTransaction(l =>
            l.MoveAsync([Held(a, 2)], [At(second, a, 2)], TestContext.Current.CancellationToken));

        outcome.Lines.ShouldBe([Held(a, 2)]);
        outcome.Shortfalls.ShouldBeEmpty("nothing was packed beyond a count");
        outcome.Levels.ShouldBeEmpty("no figure moved");
        (await Committed(a)).ShouldBe(2);
    }

    [Theory]
    [InlineData(1.5, 1.5, 0)]
    [InlineData(4, 3, 1)]
    public async Task A_refused_move_still_takes_the_quantity_the_amendment_gave_where_the_line_is_held(
        double wanted,
        double held,
        double lacking)
    {
        var a = Guid.CreateVersion7();
        Guid second = await LocationAsync("MOVE-QTY", rank: 1);
        await Seed(a, 1, reserved: 2);

        MoveOutcome outcome = await InTransaction(l =>
            l.MoveAsync([Held(a, 2)], [At(second, a, (decimal)wanted)], TestContext.Current.CancellationToken));

        outcome.Lines.ShouldBe([Held(a, (decimal)held)]);
        outcome.Shortfalls.Sum(l => l.Quantity).ShouldBe((decimal)lacking);
        outcome.Levels.ShouldHaveSingleItem().LocationId.ShouldBe(First);
        (await Committed(a)).ShouldBe((decimal)held);
    }

    [Fact]
    public async Task A_product_the_location_has_never_held_gets_its_rows_and_is_short_by_all_of_it()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        await Seed(a, 3, reserved: 1);

        MoveOutcome outcome = await InTransaction(l =>
            l.MoveAsync([Held(a, 1)], [Held(a, 1), Held(b, 0.5m)], TestContext.Current.CancellationToken));

        outcome.Lines.ShouldBe([Held(a, 1), Held(b, 0)]);
        outcome.Shortfalls.ShouldBe([Held(b, 0.5m)]);
        outcome.Levels.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            l => l.ProductId.Value.ShouldBe(b),
            l => l.Available.ShouldBe(0));
    }

    // A batch past its sellable-until instant, with the level written before it passed, as the sweep finds it.
    private async Task SeedPassed(Guid product, decimal onHand, DateTimeOffset sellableUntil, Guid? location = null)
    {
        await StockRows.SeedAsync(
            fixture,
            product,
            onHand,
            location: location,
            batch: "B1",
            sellableUntil: sellableUntil);
        await fixture.ExecuteAsync(
            "UPDATE inventory.StockItems SET Available = {1} WHERE ProductId = {0}",
            product,
            onHand);
    }

    [Fact]
    public async Task A_sweep_writes_the_level_of_a_product_whose_batch_has_passed_and_the_next_writes_nothing()
    {
        var passed = Guid.CreateVersion7();
        var later = Guid.CreateVersion7();
        var lasting = Guid.CreateVersion7();
        await SeedPassed(passed, 3, DateTimeOffset.UtcNow.AddMinutes(-1));
        await StockRows.SeedAsync(fixture, later, 2, batch: "B2", sellableUntil: DateTimeOffset.UtcNow.AddDays(1));
        await Seed(lasting, 4);

        SweepOutcome? first = await InTransaction(l => l.SweepExpiredAsync(10, TestContext.Current.CancellationToken));
        SweepOutcome? second = await InTransaction(l => l.SweepExpiredAsync(10, TestContext.Current.CancellationToken));

        first.ShouldNotBeNull().Filled.ShouldBeFalse();
        first.Levels.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            l => l.ProductId.Value.ShouldBe(passed),
            l => l.Available.ShouldBe(0, "the batch has stopped being sellable"));
        (await Available(passed)).ShouldBe(0);
        (await Available(later)).ShouldBe(2, "a batch still sellable is not swept");
        second.ShouldNotBeNull().Levels.ShouldBeEmpty("the first sweep went past that instant");
    }

    [Fact]
    public async Task A_sweep_answers_a_level_for_each_location_a_batch_of_the_product_passed_at()
    {
        var a = Guid.CreateVersion7();
        Guid second = await LocationAsync("SECOND", rank: 1);
        await Seed(a, 4);
        await SeedPassed(a, 3, DateTimeOffset.UtcNow.AddMinutes(-2));
        await SeedPassed(a, 2, DateTimeOffset.UtcNow.AddMinutes(-1), second);

        SweepOutcome? outcome =
            await InTransaction(l => l.SweepExpiredAsync(10, TestContext.Current.CancellationToken));

        outcome.ShouldNotBeNull().Levels
            .Select(l => (l.LocationId, l.Available, l.LocationAvailable))
            .ShouldBe([(First, 4m, 4m), (new LocationId(second), 4m, 0m)], ignoreOrder: true);
    }

    [Fact]
    public async Task A_sweep_leaves_a_batch_at_a_disabled_location_to_the_enable()
    {
        var a = Guid.CreateVersion7();
        Guid shut = await LocationAsync("SHUT", rank: 1, enabled: false);
        await SeedPassed(a, 3, DateTimeOffset.UtcNow.AddMinutes(-1), shut);

        SweepOutcome? outcome =
            await InTransaction(l => l.SweepExpiredAsync(10, TestContext.Current.CancellationToken));

        outcome.ShouldNotBeNull().Levels.ShouldBeEmpty("a disabled location counts towards no level");
    }

    [Fact]
    public async Task A_sweep_at_its_bound_takes_every_batch_at_the_last_instant_and_the_next_takes_the_rest()
    {
        DateTimeOffset at = DateTimeOffset.UtcNow.AddMinutes(-10);
        var first = Guid.CreateVersion7();
        var tiedA = Guid.CreateVersion7();
        var tiedB = Guid.CreateVersion7();
        var last = Guid.CreateVersion7();
        await SeedPassed(first, 1, at);
        await SeedPassed(tiedA, 1, at.AddMinutes(1));
        await SeedPassed(tiedB, 1, at.AddMinutes(1));
        await SeedPassed(last, 1, at.AddMinutes(2));

        SweepOutcome? bounded = await InTransaction(l => l.SweepExpiredAsync(2, TestContext.Current.CancellationToken));
        SweepOutcome? rest = await InTransaction(l => l.SweepExpiredAsync(2, TestContext.Current.CancellationToken));

        bounded.ShouldNotBeNull().Filled.ShouldBeTrue();
        bounded.Levels
            .Select(l => l.ProductId.Value)
            .ShouldBe([first, tiedA, tiedB], ignoreOrder: true, "a tie at the bound is taken whole");
        rest.ShouldNotBeNull().Filled.ShouldBeFalse();
        rest.Levels.ShouldHaveSingleItem().ProductId.Value.ShouldBe(last);
    }

    [Fact]
    public async Task A_sweep_while_another_transaction_sweeps_writes_nothing()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await SeedPassed(Guid.CreateVersion7(), 3, DateTimeOffset.UtcNow.AddMinutes(-1));

        await using AsyncServiceScope sweeping = fixture.Factory.Services.CreateAsyncScope();
        await using IDbContextTransaction held = await sweeping.ServiceProvider
            .GetRequiredService<InventoryDbContext>()
            .Database.BeginTransactionAsync(ct);
        (await sweeping.ServiceProvider.GetRequiredService<IStockLedger>().SweepExpiredAsync(10, ct))
            .ShouldNotBeNull();

        SweepOutcome? second = await InTransaction(l => l.SweepExpiredAsync(10, ct), commit: false);

        second.ShouldBeNull("the lock is held to the first sweep's commit, and the second gives up at once");
    }

    [Fact]
    public async Task A_sweep_waits_while_a_locations_flag_is_being_set()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid shut = await LocationAsync("SHUT", rank: 1, enabled: false);
        await SeedPassed(Guid.CreateVersion7(), 3, DateTimeOffset.UtcNow.AddMinutes(-1), shut);

        await using AsyncServiceScope setting = fixture.Factory.Services.CreateAsyncScope();
        await using IDbContextTransaction held = await setting.ServiceProvider
            .GetRequiredService<InventoryDbContext>()
            .Database.BeginTransactionAsync(ct);
        (await setting.ServiceProvider
                .GetRequiredService<IStockLedger>()
                .SetEnabledAsync(new LocationId(shut), true, ct))
            .ShouldBe(false);

        await using AsyncServiceScope sweeping = fixture.Factory.Services.CreateAsyncScope();
        InventoryDbContext db = sweeping.ServiceProvider.GetRequiredService<InventoryDbContext>();
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SET LOCK_TIMEOUT 500;", ct);
        SqlException refused = await Should.ThrowAsync<SqlException>(() =>
            sweeping.ServiceProvider.GetRequiredService<IStockLedger>().SweepExpiredAsync(10, ct));

        refused.Number.ShouldBe(1222, "a snapshot would read the location disabled and the mark would pass the batch");
    }

    [Fact]
    public async Task A_sweep_waits_while_a_passed_batch_is_being_written()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var product = Guid.CreateVersion7();
        await Seed(product, 0);
        DateTimeOffset passed = DateTimeOffset.UtcNow.AddMinutes(-1);

        await using AsyncServiceScope writing = fixture.Factory.Services.CreateAsyncScope();
        InventoryDbContext writer = writing.ServiceProvider.GetRequiredService<InventoryDbContext>();
        await using IDbContextTransaction held = await writer.Database.BeginTransactionAsync(ct);
        await writer.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO inventory.StockBatches (ProductId, LocationId, BatchCode, OnHand, SellableUntil)
            VALUES ({product}, {StockRows.FirstLocation}, N'B9', 3, {passed});
            """,
            ct);

        await using AsyncServiceScope sweeping = fixture.Factory.Services.CreateAsyncScope();
        InventoryDbContext db = sweeping.ServiceProvider.GetRequiredService<InventoryDbContext>();
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SET LOCK_TIMEOUT 500;", ct);
        SqlException refused = await Should.ThrowAsync<SqlException>(() =>
            sweeping.ServiceProvider.GetRequiredService<IStockLedger>().SweepExpiredAsync(10, ct));

        refused.Number.ShouldBe(1222, "a snapshot would not see the batch and the mark would pass it");
    }
}

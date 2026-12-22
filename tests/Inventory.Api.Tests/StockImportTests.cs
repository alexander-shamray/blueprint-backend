using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Common.Application;
using Common.Contracts.Inventory.V2;
using Inventory.Application;
using Inventory.Application.Locations.SetLocationEnabled;
using Inventory.Application.Reservations.Amend;
using Inventory.Application.Reservations.Fulfil;
using Inventory.Application.Reservations.Reinstate;
using Inventory.Application.Reservations.ReleaseStock;
using Inventory.Application.Reservations.ReserveStock;
using Inventory.Application.Stock.ImportStock;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;
using Inventory.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Inventory.Api.Tests;

/// <summary>ADR-332's import over HTTP, the registered pipeline and SQL Server.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class StockImportTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Route = "/v1/inventory/imports/stock";

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_final_page_sets_each_batch_confirms_the_location_and_announces_it_once()
    {
        Guid erp = await ExternalAsync();
        Guid product = Guid.CreateVersion7();
        await StockRows.SeedAsync(fixture, product, 2);
        DateTimeOffset asOf = DateTimeOffset.UtcNow.AddMinutes(-1);
        ImportStockCommand page = Final(
            erp,
            [
                new StockRecord(product, "A", 3.5m, Days(40), Days(30)),
                new StockRecord(product, "GONE", 9, Days(1), Days(-1)),
                new StockRecord(product, null, 1)
            ],
            asOf: asOf);

        ImportStockResult first = await ImportAsync(page);
        ImportStockResult repeat = await ImportAsync(page);

        first.Refused.ShouldBeEmpty();
        repeat.Refused.ShouldBeEmpty();
        StockLevelChanged level = (await LevelsAsync()).ShouldHaveSingleItem("a repeat moves nothing (ADR-058)");
        level.ProductId.ShouldBe(product);
        level.QuantityAvailable.ShouldBe(6.5m, "two at the first location, and the batch past its margin sells none");
        level.LocationId.ShouldBe(erp);
        level.LocationAvailable.ShouldBe(4.5m);
        (await StockRows.AvailableAsync(fixture, product)).ShouldBe(6.5m);
        (await StockAsOfAsync(erp)).ShouldBe(asOf);
    }

    [Fact]
    public async Task A_confirmation_later_than_the_databases_clock_is_recorded_as_now()
    {
        Guid erp = await ExternalAsync();

        await ImportAsync(Final(erp, [], asOf: DateTimeOffset.UtcNow.AddDays(1)));

        (await fixture.ScalarAsync<bool>(
                """
                SELECT Value = CAST(CASE WHEN StockAsOf <= SYSDATETIMEOFFSET() THEN 1 ELSE 0 END AS bit)
                FROM inventory.Locations
                WHERE Id = {0}
                """,
                erp))
            .ShouldBeTrue("a fast clock at the source must not keep old figures fresh");
    }

    [Fact]
    public async Task An_unknown_location_is_404_and_a_local_one_422_with_nothing_written()
    {
        Guid product = Guid.CreateVersion7();
        using HttpClient client = Importer();

        HttpResponseMessage unknown = await client.PostAsJsonAsync(
            Route,
            Final(Guid.CreateVersion7(), [new StockRecord(product, "A", 1)]),
            Ct);
        HttpResponseMessage local = await client.PostAsJsonAsync(
            Route,
            Final(StockRows.FirstLocation, [new StockRecord(product, "A", 1)]),
            Ct);

        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        local.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await local.Content.ReadAsStringAsync(Ct)).ShouldContain("stock.counted_here");
        (await StockRows.OnHandAsync(fixture, product)).ShouldBe(0);
        (await StockAsOfAsync(StockRows.FirstLocation)).ShouldBeNull("the confirmation rolls back with the refusal");
    }

    [Fact]
    public async Task An_operators_permission_does_not_import()
    {
        using HttpClient admin = ReservationTestSupport.Admin(fixture);

        HttpResponseMessage response = await admin.PostAsJsonAsync(Route, Final(Guid.CreateVersion7(), []), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_record_that_cannot_stand_is_refused_alone_and_the_rest_apply()
    {
        Guid erp = await ExternalAsync();
        Guid product = Guid.CreateVersion7();

        ImportStockResult result = await ImportAsync(
            Final(
                erp,
                [
                    new StockRecord(product, "NEGATIVE", -1),
                    new StockRecord(product, "FINE", 1.0001m),
                    new StockRecord(product, "GOOD", 2)
                ]));

        result.Refused.ShouldBe(
            [
                new RefusedStockRecord(product, "NEGATIVE", StockRefusals.QuantityNegative),
                new RefusedStockRecord(product, "FINE", StockRefusals.QuantityTooFine)
            ]);
        (await StockRows.OnHandAsync(fixture, product)).ShouldBe(2);
    }

    [Fact]
    public async Task Where_a_page_names_a_batch_twice_the_later_record_stands()
    {
        Guid erp = await ExternalAsync();
        Guid product = Guid.CreateVersion7();

        await ImportAsync(
            Final(erp, [new StockRecord(product, "L-1", 5), new StockRecord(product, "l-1", 3)]));

        (await StockRows.OnHandAsync(fixture, product)).ShouldBe(3, "the column's collation reads both as one batch");
    }

    [Fact]
    public async Task A_line_at_an_external_location_stays_committed_through_despatch_until_its_sale_is_in_the_figures()
    {
        Guid erp = await ExternalAsync();
        Guid product = Guid.CreateVersion7();
        Guid order = Guid.CreateVersion7();
        await ImportAsync(Final(erp, [new StockRecord(product, "A", 10)]));
        await ReserveAsync(order, product, 4, erp);

        await SendAsync(new FulfilReservationCommand(order));
        decimal committedAfterDespatch = await StockRows.CommittedAsync(fixture, product);
        decimal onHandAfterDespatch = await StockRows.OnHandAsync(fixture, product);
        int announced = (await LevelsAsync()).Length;
        ImportStockCommand settling = Final(erp, [new StockRecord(product, "A", 6)], settled: [order]);
        await ImportAsync(settling);
        await ImportAsync(settling);

        committedAfterDespatch.ShouldBe(4, "fulfilment ends no commitment there (ADR-332)");
        onHandAfterDespatch.ShouldBe(10, "nor does it lower a figure another system owns");
        (await StockRows.CommittedAsync(fixture, product)).ShouldBe(0, "once, however often the page is sent");
        (await StockRows.AvailableAsync(fixture, product)).ShouldBe(6);
        (await LevelsAsync()).Length.ShouldBe(announced, "the goods left both figures together, so the level stood");
    }

    [Fact]
    public async Task A_sale_settled_before_its_despatch_is_heard_of_is_not_taken_out_twice()
    {
        Guid erp = await ExternalAsync();
        Guid product = Guid.CreateVersion7();
        Guid order = Guid.CreateVersion7();
        await ImportAsync(Final(erp, [new StockRecord(product, "A", 10)]));
        await ReserveAsync(order, product, 4, erp);
        await ImportAsync(Final(erp, [new StockRecord(product, "A", 6)], settled: [order]));

        await SendAsync(new FulfilReservationCommand(order));

        (await ReservationTestSupport.StatusAsync(fixture, order)).ShouldBe("Fulfilled");
        (await StockRows.CommittedAsync(fixture, product)).ShouldBe(0);
        (await StockRows.OnHandAsync(fixture, product)).ShouldBe(6);
    }

    [Fact]
    public async Task An_order_across_a_local_and_an_external_location_settles_each_line_by_its_own_rule()
    {
        Guid erp = await ExternalAsync();
        Guid here = Guid.CreateVersion7();
        Guid there = Guid.CreateVersion7();
        Guid order = Guid.CreateVersion7();
        await StockRows.SeedAsync(fixture, here, 5);
        await ImportAsync(Final(erp, [new StockRecord(there, "A", 5)]));
        await SendAsync(
            new ReserveStockCommand(
                order,
                [
                    new ReservationLine(new ProductId(here), 2, new LocationId(StockRows.FirstLocation)),
                    new ReservationLine(new ProductId(there), 3, new LocationId(erp))
                ]));

        await SendAsync(new FulfilReservationCommand(order));

        (await StockRows.CommittedAsync(fixture, here)).ShouldBe(0);
        (await StockRows.OnHandAsync(fixture, here)).ShouldBe(3);
        (await StockRows.CommittedAsync(fixture, there)).ShouldBe(3);
        (await StockRows.OnHandAsync(fixture, there)).ShouldBe(5);
        (await SettledAsync(order, here)).ShouldBeTrue();
        (await SettledAsync(order, there)).ShouldBeFalse();
    }

    [Fact]
    public async Task An_order_released_after_its_sale_was_settled_gives_nothing_back_and_is_reinstated_without_a_take()
    {
        Guid erp = await ExternalAsync();
        Guid product = Guid.CreateVersion7();
        Guid order = Guid.CreateVersion7();
        await ImportAsync(Final(erp, [new StockRecord(product, "A", 4)]));
        await ReserveAsync(order, product, 4, erp);
        await ImportAsync(Final(erp, [new StockRecord(product, "A", 0)], settled: [order]));

        await SendAsync(new ReleaseStockCommand(order, CommandOrigin.User));
        decimal released = await StockRows.CommittedAsync(fixture, product);
        await SendAsync(new ReinstateReservationCommand(Guid.CreateVersion7(), order));

        released.ShouldBe(0, "the commitment went with the sale, and a second return would take it below nothing");
        (await ReservationTestSupport.StatusAsync(fixture, order)).ShouldBe("Reserved");
        (await StockRows.CommittedAsync(fixture, product)).ShouldBe(0, "the figures already count the sale");
    }

    [Fact]
    public async Task A_sale_settled_while_its_order_is_released_is_marked_and_moves_nothing()
    {
        Guid erp = await ExternalAsync();
        Guid product = Guid.CreateVersion7();
        Guid order = Guid.CreateVersion7();
        await ImportAsync(Final(erp, [new StockRecord(product, "A", 4)]));
        await ReserveAsync(order, product, 1, erp);
        await SendAsync(new ReleaseStockCommand(order, CommandOrigin.User));

        await ImportAsync(Final(erp, [new StockRecord(product, "A", 3)], settled: [order]));

        (await StockRows.CommittedAsync(fixture, product)).ShouldBe(0);
        (await SettledAsync(order, product)).ShouldBeTrue();
    }

    [Fact]
    public async Task An_amendment_heard_of_after_the_sale_was_settled_moves_nothing()
    {
        Guid erp = await ExternalAsync();
        Guid product = Guid.CreateVersion7();
        Guid added = Guid.CreateVersion7();
        Guid order = Guid.CreateVersion7();
        await ImportAsync(Final(erp, [new StockRecord(product, "A", 10), new StockRecord(added, "A", 10)]));
        await ReserveAsync(order, product, 4, erp);
        await ImportAsync(
            Final(erp, [new StockRecord(product, "A", 7), new StockRecord(added, "A", 9)], settled: [order]));

        await SendAsync(
            new AmendReservationCommand(
                order,
                1,
                [new ReservationLine(new ProductId(product), 3), new ReservationLine(new ProductId(added), 1)]));

        (await StockRows.AvailableAsync(fixture, product)).ShouldBe(7, "the figures were read after the packing");
        (await StockRows.AvailableAsync(fixture, added)).ShouldBe(9);
        (await StockRows.CommittedAsync(fixture, product)).ShouldBe(0);
        (await StockRows.CommittedAsync(fixture, added)).ShouldBe(0);
        (await SettledAsync(order, added)).ShouldBeTrue("one read settles the order at its location");
    }

    [Fact]
    public async Task An_earlier_page_lowers_its_batches_and_neither_settles_confirms_nor_counts_a_shortfall()
    {
        Guid erp = await ExternalAsync(confirmed: false);
        Guid product = Guid.CreateVersion7();
        Guid order = Guid.CreateVersion7();
        var read = Guid.CreateVersion7();
        await ImportAsync(Page(erp, read, [new StockRecord(product, "A", 5)]));
        await ReserveAsync(order, product, 5, erp);

        await ImportAsync(Page(erp, read, [new StockRecord(product, "A", 0)]));
        decimal committed = await StockRows.CommittedAsync(fixture, product);
        DateTimeOffset? asOf = await StockAsOfAsync(erp);
        decimal shortfall = await ShortfallAsync(erp, product);
        await ImportAsync(Final(erp, [], settled: [order], read: read));

        committed.ShouldBe(5);
        asOf.ShouldBeNull();
        shortfall.ShouldBe(0, "the sale it has not settled yet is why the batch is gone");
        (await StockRows.CommittedAsync(fixture, product)).ShouldBe(0);
        (await StockAsOfAsync(erp)).ShouldNotBeNull();
        (await ShortfallAsync(erp, product)).ShouldBe(0);
    }

    [Fact]
    public async Task A_snapshot_zeroes_what_it_did_not_name_with_its_final_page_and_an_unfinished_one_does_not()
    {
        Guid erp = await ExternalAsync();
        Guid kept = Guid.CreateVersion7();
        Guid gone = Guid.CreateVersion7();
        await ImportAsync(Final(erp, [new StockRecord(kept, "A", 2), new StockRecord(gone, "A", 7)]));
        await StockRows.SeedAsync(fixture, gone, 1);
        var read = Guid.CreateVersion7();

        await ImportAsync(Page(erp, read, [new StockRecord(kept, "A", 3)], ImportKind.Snapshot));
        decimal unfinished = await StockRows.AvailableAsync(fixture, gone);
        await ImportAsync(Final(erp, [new StockRecord(kept, "B", 1)], read: read, kind: ImportKind.Snapshot));

        unfinished.ShouldBe(8);
        (await StockRows.AvailableAsync(fixture, kept)).ShouldBe(4, "an earlier page of the read named its batch");
        (await StockRows.AvailableAsync(fixture, gone)).ShouldBe(1, "another location's stock is not the snapshot's");
        StockLevelChanged last = (await LevelsAsync()).Last(l => l.ProductId == gone);
        last.QuantityAvailable.ShouldBe(1);
        last.LocationAvailable.ShouldBe(0);
    }

    [Fact]
    public async Task A_figure_below_what_is_committed_is_taken_and_counted_once_until_it_clears()
    {
        Guid erp = await ExternalAsync();
        Guid product = Guid.CreateVersion7();
        await ImportAsync(Final(erp, [new StockRecord(product, "A", 5)]));
        await ReserveAsync(Guid.CreateVersion7(), product, 4, erp);
        await fixture.ProcessOutboxBatchAsync();

        long first = await CountedAsync(() => ImportAsync(Final(erp, [new StockRecord(product, "A", 1)])));
        decimal shortfall = await ShortfallAsync(erp, product);
        decimal available = await StockRows.AvailableAsync(fixture, product);
        long stillShort = await CountedAsync(() => ImportAsync(Final(erp, [new StockRecord(product, "A", 2)])));
        long cleared = await CountedAsync(() => ImportAsync(Final(erp, [new StockRecord(product, "A", 4)])));
        long again = await CountedAsync(() => ImportAsync(Final(erp, [new StockRecord(product, "A", 3)])));

        first.ShouldBe(1);
        shortfall.ShouldBe(3);
        available.ShouldBe(0);
        stillShort.ShouldBe(0, "one shortfall, whatever its size, until it clears");
        cleared.ShouldBe(0);
        again.ShouldBe(1);
    }

    [Fact]
    public async Task A_disabled_locations_figures_are_taken_and_announce_nothing_until_it_is_enabled()
    {
        Guid erp = await ExternalAsync(enabled: false);
        Guid product = Guid.CreateVersion7();

        await ImportAsync(Final(erp, [new StockRecord(product, "A", 5)]));
        StockLevelChanged[] shut = await LevelsAsync();
        using HttpClient admin = ReservationTestSupport.Admin(fixture);
        HttpResponseMessage enabled = await admin.PutAsJsonAsync(
            $"/v1/inventory/locations/{erp}/enabled",
            new { enabled = true },
            Ct);

        shut.ShouldBeEmpty();
        enabled.StatusCode.ShouldBe(HttpStatusCode.NoContent, "the import is what confirms the figures");
        StockLevelChanged level = (await LevelsAsync()).ShouldHaveSingleItem();
        level.QuantityAvailable.ShouldBe(5);
        level.LocationId.ShouldBe(erp);
        level.LocationAvailable.ShouldBe(5);
    }

    [Fact]
    public async Task A_first_figure_of_nothing_at_an_enabled_location_is_announced()
    {
        Guid erp = await ExternalAsync();
        Guid product = Guid.CreateVersion7();

        await ImportAsync(Final(erp, [new StockRecord(product, "A", 0)]));

        (await LevelsAsync()).ShouldHaveSingleItem().QuantityAvailable.ShouldBe(0);
    }

    [Fact]
    public async Task A_batch_re_dated_after_it_passed_and_before_the_sweep_still_takes_its_level_down()
    {
        Guid erp = await ExternalAsync();
        Guid product = Guid.CreateVersion7();
        await StockRows.SeedAsync(fixture, product, 5, location: erp, batch: "A", sellableUntil: Days(-1));
        // The level as it was published while the batch still sold.
        await fixture.ExecuteAsync("UPDATE inventory.StockItems SET Available = 5 WHERE ProductId = {0}", product);

        await ImportAsync(Final(erp, [new StockRecord(product, "A", 0)]));

        (await LevelsAsync()).ShouldHaveSingleItem().QuantityAvailable.ShouldBe(
            0,
            "the sweep finds a batch by the instant the page has just overwritten (ADR-328)");
    }

    [Fact]
    public async Task A_page_at_both_bounds_is_taken_in_one_request()
    {
        Guid erp = await ExternalAsync();
        StockRecord[] records =
        [
            .. Enumerable
                .Range(0, ImportStockCommand.MaxRecords)
                .Select(_ => new StockRecord(Guid.CreateVersion7(), "A", 5))
        ];
        Guid[] orders =
        [
            .. Enumerable.Range(0, ImportStockCommand.MaxSettledOrders).Select(_ => Guid.CreateVersion7())
        ];

        ImportStockResult result = await ImportAsync(Final(erp, records, settled: orders));

        result.Refused.ShouldBeEmpty();
        (await LevelsAsync()).Length.ShouldBe(records.Length);
    }

    [Fact]
    public async Task A_page_and_a_flag_change_send_as_many_commands_whatever_the_products_they_announce()
    {
        Guid erp = await ExternalAsync();
        // Both sizes fit one of EF Core's batches, so the outbox rows are one command either way.
        ImportStockCommand small = Final(erp, Records(10));
        ImportStockCommand large = Final(erp, Records(20));

        int smallPage = await SqlCommandCounter.CountAsync(() => ImportHereAsync(small));
        int smallFlag = await SqlCommandCounter.CountAsync(() => SendAsync(new SetLocationEnabledCommand(erp, false)));
        await SendAsync(new SetLocationEnabledCommand(erp, true));
        int largePage = await SqlCommandCounter.CountAsync(() => ImportHereAsync(large));
        int largeFlag = await SqlCommandCounter.CountAsync(() => SendAsync(new SetLocationEnabledCommand(erp, false)));

        (await LevelsAsync()).Length.ShouldBe(10 + 10 + 10 + 20 + 30, "each act announced every product it moved");
        smallPage.ShouldBeGreaterThan(0);
        largePage.ShouldBe(smallPage, "a command for each product meets the deadline on a slow link (§9.7)");
        smallFlag.ShouldBeGreaterThan(0);
        largeFlag.ShouldBe(smallFlag, "a location's products are as many as its source holds");

        static StockRecord[] Records(int count) =>
            [.. Enumerable.Range(0, count).Select(_ => new StockRecord(Guid.CreateVersion7(), "A", 5))];
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task No_interleaving_counts_a_unit_twice_or_loses_one(int seed)
    {
        const decimal shelf = 200;
        Random random = new(seed);
        Guid erp = await ExternalAsync();
        Guid product = Guid.CreateVersion7();
        await ImportAsync(Final(erp, [new StockRecord(product, "A", shelf)]));
        List<Sale> sales = [];

        for (int step = 0; step < 60; step++)
        {
            Sale? sale = sales.Count == 0 ? null : sales[random.Next(sales.Count)];
            string act;
            switch (random.Next(7))
            {
                case 0 or 1:
                    var placed = new Sale { Quantity = random.Next(1, 5) };
                    act = $"reserve {placed.Quantity}";
                    await ReserveAsync(placed.Order, product, placed.Quantity, erp);
                    sales.Add(placed);
                    break;
                case 2 when sale is { Packed: false, Released: false, Despatched: false }:
                    sale.Quantity = random.Next(0, 5);
                    act = $"amend to {sale.Quantity}";
                    await SendAsync(
                        new AmendReservationCommand(
                            sale.Order,
                            ++sale.Revision,
                            [new ReservationLine(new ProductId(product), sale.Quantity)]));
                    break;
                case 3 when sale is { Released: false }:
                    act = "pack";
                    sale.Packed = true;
                    break;
                case 4 when sale is { Packed: true, Released: false }:
                    act = "despatch";
                    sale.Despatched = true;
                    await SendAsync(new FulfilReservationCommand(sale.Order));
                    break;
                case 5 when sale is { Despatched: false }:
                    act = "release";
                    sale.Released = true;
                    await SendAsync(new ReleaseStockCommand(sale.Order, CommandOrigin.User));
                    break;
                default:
                    // The source posts some of the documents it was sent, and the figures it answers with name them.
                    foreach (Sale sent in sales.Where(s => s.Packed && random.Next(2) == 0))
                        sent.Posted = true;
                    Sale[] posted = [.. sales.Where(s => s.Posted)];
                    act = $"import with {posted.Length} posted";
                    await ImportAsync(
                        Final(
                            erp,
                            [new StockRecord(product, "A", shelf - posted.Sum(s => s.Quantity))],
                            settled: [.. posted.Select(s => s.Order)]));
                    break;
            }

            // A sale is out of the level once, from its reserve on; one released after it was posted is still out at
            // the source, which is the safe direction.
            decimal sold = sales.Where(s => !s.Released || s.Posted).Sum(s => s.Quantity);
            decimal available = await StockRows.AvailableAsync(fixture, product);
            available.ShouldBe(shelf - sold, $"seed {seed}, step {step}: {act}");
        }
    }

    private sealed class Sale
    {
        public Guid Order { get; } = Guid.CreateVersion7();
        public decimal Quantity { get; set; }
        public int Revision { get; set; }
        public bool Packed { get; set; }
        public bool Posted { get; set; }
        public bool Despatched { get; set; }
        public bool Released { get; set; }
    }

    private static DateTimeOffset Days(int days) => DateTimeOffset.UtcNow.AddDays(days);

    private static ImportStockCommand Page(
        Guid location,
        Guid read,
        StockRecord[] records,
        ImportKind kind = ImportKind.Changes) =>
        new(location, kind.ToString(), read, Last: false, records);

    private static ImportStockCommand Final(
        Guid location,
        StockRecord[] records,
        Guid[]? settled = null,
        DateTimeOffset? asOf = null,
        Guid? read = null,
        ImportKind kind = ImportKind.Changes) =>
        new(
            location,
            kind.ToString(),
            read ?? Guid.CreateVersion7(),
            Last: true,
            records,
            settled,
            asOf ?? DateTimeOffset.UtcNow);

    private HttpClient Importer()
    {
        HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, InventoryPermissions.Import);
        return client;
    }

    private async Task<ImportStockResult> ImportAsync(ImportStockCommand page)
    {
        using HttpClient client = Importer();
        HttpResponseMessage response = await client.PostAsJsonAsync(Route, page, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));

        return (await response.Content.ReadFromJsonAsync<ImportStockResult>(Ct))!;
    }

    private async Task<Guid> ExternalAsync(bool enabled = true, bool confirmed = true)
    {
        var id = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO inventory.Locations (Id, Code, Name, Rank, Enabled, StockSource, StockAsOf)
            VALUES ({0}, N'ERP', N'Erp', 1, {1}, N'External', CASE WHEN {2} = 1 THEN SYSDATETIMEOFFSET() END)
            """,
            id,
            enabled,
            confirmed);
        return id;
    }

    // Without the HTTP client, so the counter's context reaches the statements.
    private async Task ImportHereAsync(ImportStockCommand page)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Result<ImportStockResult> result =
            await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(page, Ct);
        result.IsSuccess.ShouldBeTrue();
    }

    private async Task SendAsync<TCommand>(TCommand command)
        where TCommand : ICommand<Result>
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Result result = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(command, Ct);
        result.IsSuccess.ShouldBeTrue(typeof(TCommand).Name);
    }

    private async Task ReserveAsync(Guid order, Guid product, decimal quantity, Guid location)
    {
        await SendAsync(
            new ReserveStockCommand(
                order,
                [new ReservationLine(new ProductId(product), quantity, new LocationId(location))]));
        (await ReservationTestSupport.StatusAsync(fixture, order)).ShouldBe("Reserved");
    }

    private async Task<StockLevelChanged[]> LevelsAsync() =>
    [
        .. (await fixture.OutboxAsync())
            .Where(r => r.MessageType.Contains(nameof(StockLevelChanged), StringComparison.Ordinal))
            .OrderBy(r => r.OccurredAt)
            .Select(r => JsonSerializer.Deserialize<StockLevelChanged>(r.Payload, fixture.OutboxJson.Options)!)
    ];

    // What the local lane counts of the outbox rows the act staged.
    private async Task<long> CountedAsync(Func<Task> act)
    {
        long observed = 0;
        using MeterListener listener = new()
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == "Inventory.Reservations" &&
                    instrument.Name == "inventory.import.shortfall")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref observed, value));
        listener.Start();

        await act();
        await fixture.ProcessOutboxBatchAsync();

        return Interlocked.Read(ref observed);
    }

    private Task<decimal> ShortfallAsync(Guid location, Guid product) =>
        fixture.ScalarAsync<decimal>(
            "SELECT Value = Shortfall FROM inventory.LocationStocks WHERE LocationId = {0} AND ProductId = {1}",
            location,
            product);

    private Task<DateTimeOffset?> StockAsOfAsync(Guid location) =>
        fixture.ScalarAsync<DateTimeOffset?>(
            "SELECT Value = StockAsOf FROM inventory.Locations WHERE Id = {0}",
            location);

    private Task<bool> SettledAsync(Guid order, Guid product) =>
        fixture.ScalarAsync<bool>(
            "SELECT Value = Settled FROM inventory.ReservationLines WHERE OrderId = {0} AND ProductId = {1}",
            order,
            product);
}

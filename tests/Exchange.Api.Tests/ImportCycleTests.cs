using Common.Application;
using Common.Domain;
using Exchange.Application.Connector;
using Exchange.Application.Flows.GetStatus;
using Exchange.Application.Flows.RequestFull;
using Exchange.Application.Journal;
using Exchange.Application.Journal.GetRefusals;
using Exchange.Application.Neighbours;
using Exchange.Domain.Flows;
using Exchange.Infrastructure.Erp;
using Exchange.Infrastructure.Import;
using Exchange.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>A whole cycle over a real engine: what is read when, and what a refusal, a fault or another host does to it
/// (ADR-368).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ImportCycleTests(ServiceFixture fixture) : IAsyncLifetime
{
    private readonly FakeErp _erp = new();
    private readonly FakeCatalog _catalog = new();
    private readonly FakeStock _stock = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));

    private ServiceProvider _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        _host = Compose(_erp);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Products_are_read_before_prices_and_both_before_a_locations_stock()
    {
        await RunAsync();

        _erp.Asked.ShouldBe(["products after none", "prices after none", "SHOP-1 snapshot after none"]);
        _stock.Pages.ShouldHaveSingleItem().AsOf.ShouldBe(FakeErp.AsOf, "an empty last page still confirms");
    }

    [Fact]
    public async Task Each_flow_is_read_again_from_its_cursor_when_its_own_interval_has_passed()
    {
        await RunAsync();
        _erp.Asked.Clear();

        await RunAsync();
        _erp.Asked.ShouldBeEmpty();

        await RunAsync(TimeSpan.FromMinutes(1));
        _erp.Asked.ShouldBe(["SHOP-1 changes after stock-1"]);
        _erp.Asked.Clear();

        await RunAsync(TimeSpan.FromMinutes(4));
        _erp.Asked.ShouldBe(
            ["products after products-1", "prices after prices-1", "SHOP-1 changes after stock-1"]);
    }

    [Fact]
    public async Task The_simulated_erp_reaches_both_neighbours_and_so_does_what_it_changes()
    {
        await using SimulatedErp erp = await SimulatedErp.StartAsync();
        _stock.Locations.Add(new ExternalLocation(Guid.CreateVersion7(), "SHOP-2", Confirmed: false));
        await using ServiceProvider host = Compose(new HttpErpConnector(erp.Client()));

        await RunAsync(host);

        _catalog.Products.Count.ShouldBe(8);
        _catalog.Prices.Single(price => price.ExternalId == "SIM-LAMP").Amount.ShouldBe(54.90m);
        StockImportPage[] shop = [.. _stock.Pages.Where(page => page.LocationId == FakeStock.Shop)];
        shop.Length.ShouldBe(2);
        shop.ShouldAllBe(page => page.Snapshot && page.ReadId == shop[0].ReadId);
        shop.Select(page => page.AsOf is not null).ShouldBe([false, true]);
        shop.Sum(page => page.Records.Count).ShouldBe(7);
        _stock.Pages.Count(page => page.LocationId != FakeStock.Shop).ShouldBe(1);

        _catalog.Products.Clear();
        _catalog.Prices.Clear();
        _stock.Pages.Clear();
        await RunAsync(host, TimeSpan.FromMinutes(5));

        _catalog.Products.Select(product => product.ExternalId).ShouldBe(["SIM-MILK", "SIM-NEW"]);
        _catalog.Prices.Select(price => price.ExternalId).ShouldBe(["SIM-LAMP", "SIM-NEW"]);
        _stock.Pages[0].Snapshot.ShouldBeFalse();
        _stock.Pages[0].Records.ShouldHaveSingleItem().OnHand.ShouldBe(60.25m);
        (await RefusalsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refused_record_is_kept_for_a_person_until_it_is_accepted_and_the_rest_of_its_page_stands()
    {
        _erp.Products = _ => FakeErp.Page("c", FakeErp.Product("GOOD"), FakeErp.Product("BAD"));
        _catalog.Refused["BAD"] = new RefusalReason("product.barcode_taken", "Another product has it.");

        await RunAsync();
        await RunAsync(TimeSpan.FromMinutes(5));

        RefusalDto refusal = (await RefusalsAsync()).ShouldHaveSingleItem();
        refusal.Flow.ShouldBe("products");
        refusal.ExternalId.ShouldBe("BAD");
        refusal.Reason.ShouldBe("product.barcode_taken");
        refusal.Message.ShouldBe("Another product has it.");
        refusal.Count.ShouldBe(2);
        refusal.LastSeenAt.ShouldBe(refusal.FirstSeenAt.AddMinutes(5));
        (await StatusAsync()).Single(flow => flow.Flow == "products").OpenRefusals.ShouldBe(1);

        _catalog.Refused.Clear();
        await RunAsync(TimeSpan.FromMinutes(5));

        (await RefusalsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_full_read_that_does_not_repeat_a_refusal_ends_it()
    {
        _erp.Prices = _ => FakeErp.Page("c", FakeErp.Price("GONE", 100));
        _catalog.Refused["GONE"] = new RefusalReason("product.not_found", null);
        await RunAsync();

        _erp.Prices = _ => FakeErp.Page<ErpPrice>("c");
        await RunAsync(TimeSpan.FromMinutes(5));
        (await RefusalsAsync()).Count.ShouldBe(1, "a read of changes says nothing of what it leaves out");

        await SendAsync(new RequestFullCommand("prices"));
        _erp.Asked.Clear();
        await RunAsync(TimeSpan.FromMinutes(1));

        _erp.Asked.ShouldContain("prices after none");
        _erp.Asked.ShouldNotContain("products after none");
        (await RefusalsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_record_the_protocol_does_not_have_is_refused_alone()
    {
        _erp.Products = _ => FakeErp.Page(
            "c",
            new ErpRecord<ErpProduct>("ODD", null),
            FakeErp.Product("GOOD"),
            new ErpRecord<ErpProduct>(null, null));

        await RunAsync();

        _catalog.Products.ShouldHaveSingleItem().ExternalId.ShouldBe("GOOD");
        (await RefusalsAsync()).Select(refusal => (refusal.ExternalId, refusal.Reason)).ShouldBe(
            [("ODD", ExchangeRefusals.RecordMalformed), ("", ExchangeRefusals.RecordMalformed)],
            ignoreOrder: true);
    }

    [Fact]
    public async Task A_figure_goes_by_the_products_own_id_and_stops_being_sold_its_margin_before_the_expiry()
    {
        DateTimeOffset expiry = new(2027, 1, 10, 0, 0, 0, TimeSpan.Zero);
        Guid elsewhere = Guid.CreateVersion7();
        _catalog.Known["LINKED"] = elsewhere;
        _erp.Products = _ => FakeErp.Page("c", FakeErp.Product("MILK"));
        _erp.Stock = (_, _) => FakeErp.StockPage(
            "s",
            FakeErp.Figure("MILK", 2.5m, "B1", expiry),
            FakeErp.Figure("LINKED", 1m),
            FakeErp.Figure("NOBODYS", 9m, "B9"));

        await RunAsync();

        _stock.Pages.ShouldHaveSingleItem().Records.ShouldBe(
        [
            new StockImport(
                _catalog.Known["MILK"],
                "B1",
                2.5m,
                expiry,
                expiry.AddDays(-FakeCatalog.MarginDays)),
            new StockImport(elsewhere, "", 1m, null, null)
        ]);
        RefusalDto refusal = (await RefusalsAsync()).ShouldHaveSingleItem();
        refusal.ShouldSatisfyAllConditions(
            r => r.Flow.ShouldBe("stock"),
            r => r.LocationId.ShouldBe(FakeStock.Shop),
            r => r.ExternalId.ShouldBe("NOBODYS"),
            r => r.Batch.ShouldBe("B9"),
            r => r.Reason.ShouldBe(ExchangeRefusals.ProductUnknown));
    }

    [Fact]
    public async Task An_identifier_with_a_space_at_its_end_is_nobodys_and_fails_no_page()
    {
        _erp.Products = _ => FakeErp.Page("c", FakeErp.Product("MILK"));
        _erp.Stock = (_, _) => FakeErp.StockPage(
            "s",
            FakeErp.Figure("MILK", 1m, "B1"),
            FakeErp.Figure("MILK ", 2m, "B2"));

        await RunAsync();

        _stock.Pages.ShouldHaveSingleItem().Records.ShouldHaveSingleItem().OnHand.ShouldBe(1m);
        (await RefusalsAsync()).ShouldHaveSingleItem().Reason.ShouldBe(ExchangeRefusals.ProductUnknown);
    }

    [Fact]
    public async Task A_figure_inventory_refuses_is_kept_by_the_erps_identifier()
    {
        _erp.Products = _ => FakeErp.Page("c", FakeErp.Product("MILK"));
        _erp.Stock = (_, _) => FakeErp.StockPage("s", FakeErp.Figure("MILK", 1m, "B1"), FakeErp.Figure("MILK", 1m));
        _catalog.Known["MILK"] = Guid.CreateVersion7();
        _stock.Refused[_catalog.Known["MILK"]] = "stock.refused";

        await RunAsync();

        (await RefusalsAsync()).Select(refusal => (refusal.ExternalId, refusal.Batch, refusal.Reason)).ShouldBe(
            [("MILK", "B1", "stock.refused"), ("MILK", "", "stock.refused")],
            ignoreOrder: true);
    }

    [Fact]
    public async Task Nothing_is_priced_or_counted_before_the_products_have_been_read_whole()
    {
        _catalog.Arriving = () => throw new HttpRequestException("Catalog is down.");
        _erp.Products = _ => FakeErp.Page("c", FakeErp.Product("MILK"));

        await RunAsync();

        _erp.Asked.ShouldBe(["products after none"]);
        _stock.Pages.ShouldBeEmpty();
        (await StatusAsync()).ShouldHaveSingleItem().FailingSince.ShouldBe(_clock.GetUtcNow());

        _catalog.Arriving = () => Task.CompletedTask;
        await RunAsync(FlowPace.RetryDelay);

        _stock.Pages.ShouldHaveSingleItem();
        (await StatusAsync()).ShouldAllBe(flow => flow.FailingSince == null);
    }

    [Fact]
    public async Task One_flows_fault_stops_no_other()
    {
        _erp.Prices = _ => throw new ConnectorFaultException("down");

        await RunAsync();

        _stock.Pages.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_page_whose_next_is_itself_ends_the_flow_and_not_the_cycle()
    {
        _erp.Products = after => new ErpPage<ErpProduct>([], "again", More: true);

        await RunAsync();

        _erp.Asked.ShouldBe(["products after none", "products after again"]);
    }

    [Fact]
    public async Task Cursors_that_never_end_hold_their_flow_for_one_turn_and_no_other()
    {
        await RunAsync();
        _erp.Asked.Clear();
        _erp.Products = after =>
        {
            _clock.Advance(ImportCycle.FlowTurn / 4);
            return new ErpPage<ErpProduct>([], after == "a" ? "b" : "a", More: true);
        };

        await RunAsync(TimeSpan.FromMinutes(5));

        _erp.Asked.Count(asked => asked.StartsWith("products", StringComparison.Ordinal)).ShouldBe(4);
        _erp.Asked[^2..].ShouldBe(["prices after prices-1", "SHOP-1 changes after stock-1"]);

        _erp.Asked.Clear();
        await RunAsync();
        _erp.Asked[0].ShouldBe("products after b", "the read goes on where its turn ended");
    }

    [Fact]
    public async Task A_page_its_own_rows_cannot_hold_is_its_flows_failure_and_not_the_cycles()
    {
        await RunAsync();
        _erp.Asked.Clear();

        // Longer than the cursor's column, which the real connector refuses before this.
        _erp.Products = _ => FakeErp.Page<ErpProduct>(new string('c', ImportFlow.MaxCursorLength + 1));
        await RunAsync(TimeSpan.FromMinutes(5));

        _erp.Asked[^1].ShouldBe("SHOP-1 changes after stock-1");
        (await StatusAsync()).Single(flow => flow.FailingSince is not null).Flow.ShouldBe("products");
    }

    [Fact]
    public async Task Two_long_identifiers_that_part_inside_a_character_are_kept_as_one_refusal()
    {
        string stem = new('A', JournalKey.MaxLength - 1);
        _erp.Products = _ => FakeErp.Page(
            "c",
            new ErpRecord<ErpProduct>(stem + "\U0001F600", null),
            new ErpRecord<ErpProduct>(stem + "\U0001F9FF", null));

        await RunAsync();

        (await RefusalsAsync()).ShouldHaveSingleItem().ExternalId.ShouldBe(stem);
    }

    [Fact]
    public async Task A_cursor_the_connector_no_longer_holds_starts_the_read_over()
    {
        await RunAsync();
        _erp.Asked.Clear();
        _erp.Stock = (after, _) => after is null ? FakeErp.StockPage("fresh") : null;

        await RunAsync(TimeSpan.FromMinutes(1));
        await RunAsync(FlowPace.RetryDelay);

        _erp.Asked.ShouldBe(["SHOP-1 changes after stock-1", "SHOP-1 snapshot after none"]);
    }

    [Fact]
    public async Task A_page_of_another_read_than_the_one_under_way_is_not_handed_over()
    {
        _erp.Stock = (after, _) => after is null
            ? FakeErp.StockPage("p2") with { More = true }
            : FakeErp.StockPage("s") with { ReadId = Guid.CreateVersion7() };

        await RunAsync();

        _stock.Pages
            .ShouldHaveSingleItem("the snapshot would otherwise end on another's figures")
            .AsOf.ShouldBeNull();

        _erp.Asked.Clear();
        _erp.Stock = (_, _) => FakeErp.StockPage("s");
        await RunAsync(FlowPace.RetryDelay);

        _erp.Asked.ShouldBe(["SHOP-1 snapshot after none"]);
    }

    [Fact]
    public async Task A_long_outage_is_followed_by_a_read_of_everything()
    {
        await RunAsync();
        _erp.Stock = (_, _) => throw new ConnectorFaultException("down");
        await RunAsync(TimeSpan.FromMinutes(1));
        await RunAsync(TimeSpan.FromMinutes(15));

        _erp.Stock = (_, _) => FakeErp.StockPage("back");
        await RunAsync(FlowPace.RetryDelay);
        _erp.Asked[^1].ShouldBe("SHOP-1 snapshot after none");
    }

    [Fact]
    public async Task An_inventory_that_does_not_list_its_locations_is_an_outage_of_their_stock()
    {
        await RunAsync();
        _stock.Down = true;
        await RunAsync(TimeSpan.FromMinutes(1));

        FlowStatus failing = (await StatusAsync()).Single(flow => flow.FailingSince is not null);
        failing.LocationId.ShouldBe(FakeStock.Shop);
        failing.FailingSince.ShouldBe(_clock.GetUtcNow());

        await RunAsync(TimeSpan.FromMinutes(15));
        _stock.Down = false;
        await RunAsync(FlowPace.RetryDelay);
        await RunAsync(FlowPace.RetryDelay);

        _erp.Asked[^1].ShouldBe("SHOP-1 snapshot after none");
        (await StatusAsync()).ShouldAllBe(flow => flow.FailingSince == null);
    }

    [Fact]
    public async Task A_figure_the_protocol_does_not_have_is_kept_by_its_batch_until_that_batch_is_accepted()
    {
        _erp.Products = _ => FakeErp.Page("c", FakeErp.Product("MILK"));
        _erp.Stock = (_, _) => FakeErp.StockPage(
            "s",
            new ErpRecord<ErpStock>("MILK", null, "B1"),
            new ErpRecord<ErpStock>("MILK", null, "B2"));
        await RunAsync();
        (await RefusalsAsync()).Select(refusal => refusal.Batch).ShouldBe(["B1", "B2"], ignoreOrder: true);

        _erp.Stock = (_, _) => FakeErp.StockPage("s2", FakeErp.Figure("MILK", 1m, "B1"));
        await RunAsync(TimeSpan.FromMinutes(1));

        (await RefusalsAsync()).ShouldHaveSingleItem().Batch.ShouldBe("B2");
    }

    [Fact]
    public async Task A_location_that_lost_its_confirmation_is_read_whole()
    {
        await RunAsync();
        _erp.Asked.Clear();
        _stock.Locations[0] = _stock.Locations[0] with { Confirmed = false };

        await RunAsync();

        _erp.Asked.ShouldBe(["SHOP-1 snapshot after none"]);
    }

    [Fact]
    public async Task A_location_counted_here_again_keeps_neither_its_cursor_nor_its_refusals()
    {
        _erp.Stock = (_, _) => FakeErp.StockPage("s", FakeErp.Figure("NOBODYS", 1m));
        await RunAsync();
        (await RefusalsAsync()).Count.ShouldBe(1);

        _stock.Locations.Clear();
        await RunAsync();

        (await RefusalsAsync()).ShouldBeEmpty();
        (await StatusAsync()).Select(flow => flow.Flow).ShouldBe(["prices", "products"]);
    }

    [Fact]
    public async Task A_flow_the_connector_does_not_offer_is_never_asked_for()
    {
        _erp.Offered = new ErpCapabilities(Products: false, Prices: false, Stock: true, Documents: true);

        await RunAsync();

        _erp.Asked.ShouldBe(["SHOP-1 snapshot after none"]);
    }

    [Fact]
    public async Task A_cycle_reads_nothing_while_another_hosts_holds_the_imports()
    {
        await fixture.ExecuteAsync(
            "INSERT INTO exchange.ImportLeases (Id, Holder, LockedUntil) " +
            "VALUES (1, NEWID(), DATEADD(minute, 1, SYSDATETIMEOFFSET()))");

        await RunAsync();
        _erp.Asked.ShouldBeEmpty();

        await fixture.ExecuteAsync("UPDATE exchange.ImportLeases SET LockedUntil = SYSDATETIMEOFFSET()");
        await RunAsync();
        _erp.Asked.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task A_page_that_outlived_its_lease_moves_nothing_and_ends_the_cycle()
    {
        _erp.Products = _ => FakeErp.Page("c", FakeErp.Product("MILK"));
        _catalog.Arriving = () => fixture.ExecuteAsync(
            "UPDATE exchange.ImportLeases " +
            "SET Holder = NEWID(), LockedUntil = DATEADD(minute, 1, SYSDATETIMEOFFSET())");

        await RunAsync();

        _erp.Asked.ShouldBe(["products after none"]);
        (await StatusAsync()).ShouldBeEmpty();
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM exchange.KnownProducts")).ShouldBe(0);
    }

    [Fact]
    public async Task A_finished_cycle_leaves_the_imports_free_for_the_next_host()
    {
        await RunAsync();

        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM exchange.ImportLeases WHERE LockedUntil > SYSDATETIMEOFFSET()")).ShouldBe(0);
    }

    [Fact]
    public void A_page_and_the_calls_it_makes_end_inside_the_lease() =>
        ImportCycle.PageBudget.ShouldBeLessThan(
            TimeSpan.FromSeconds(Infrastructure.Persistence.ImportLease.LeaseSeconds));

    private ServiceProvider Compose(IErpConnector connector) =>
        ExchangingHost.Compose(fixture.ConnectionString, _clock, connector, _catalog, _stock);

    private Task RunAsync(TimeSpan later = default) => RunAsync(_host, later);

    private async Task RunAsync(ServiceProvider host, TimeSpan later = default)
    {
        _clock.Advance(later);

        // The worker as the host starts it, one pass at a time.
        await host.GetServices<IHostedService>().OfType<ImportWorker>().Single().RunOnceAsync(Ct);
    }

    private async Task<IReadOnlyList<RefusalDto>> RefusalsAsync()
    {
        await using AsyncServiceScope scope = _host.CreateAsyncScope();

        return (await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .QueryAsync(new GetRefusalsQuery(null, null, 50), Ct)).Items;
    }

    private async Task<IReadOnlyList<FlowStatus>> StatusAsync()
    {
        await using AsyncServiceScope scope = _host.CreateAsyncScope();

        return (await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .QueryAsync(new GetStatusQuery(), Ct)).Flows;
    }

    private async Task SendAsync(ICommand<Result> command)
    {
        await using AsyncServiceScope scope = _host.CreateAsyncScope();

        (await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(command, Ct))
            .IsSuccess.ShouldBeTrue();
    }
}

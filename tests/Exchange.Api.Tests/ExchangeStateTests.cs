using System.Diagnostics.Metrics;
using Common.Application;
using Exchange.Application.Connector;
using Exchange.Application.Flows;
using Exchange.Application.Sales.RecordOrderCancelled;
using Exchange.Application.Sales.RecordOrderPacked;
using Exchange.Domain.Flows;
using Exchange.Domain.Sales;
using Exchange.Infrastructure.Export;
using Exchange.Infrastructure.Import;
using Exchange.Infrastructure.Observability;
using Exchange.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>The gauges the four Exchange alerts read (§13.6), over the real tables.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ExchangeStateTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Stale = "exchange.import.stale";
    private const string Refusals = "exchange.import.refusals.open";
    private const string Overdue = "exchange.export.overdue";
    private const string Refused = "exchange.export.refused";

    private static readonly Guid Milk = Guid.Parse("0199e0a0-0000-7000-8000-000000000021");
    private static readonly TimeSpan Late = ExchangeStats.SaleOverdueAfter + TimeSpan.FromMinutes(1);

    private readonly FakeErp _erp = new();
    private readonly FakeCatalog _catalog = new();
    private readonly FakeStock _stock = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));

    private ServiceProvider _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await fixture.ExecuteAsync(
            "INSERT INTO exchange.KnownProducts (ExternalId, ProductId, ShelfLifeMarginDays) VALUES ({0}, {1}, 0)",
            "MILK",
            Milk);
        _host = ExchangingHost.Compose(fixture.ConnectionString, _clock, _erp, _catalog, _stock);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_flow_is_stale_once_its_last_read_is_older_than_its_age_and_until_it_is_read_again()
    {
        await ImportAsync();
        Read(Stale).ShouldBe(new() { ["products"] = 0, ["prices"] = 0, ["stock"] = 0 });

        _clock.Advance(new ImportOptions().StaleAfter(FlowKind.Stock) + TimeSpan.FromSeconds(1));
        Read(Stale).ShouldBe(new() { ["products"] = 1, ["prices"] = 1, ["stock"] = 1 });

        await ImportAsync();
        Read(Stale).ShouldBe(new() { ["products"] = 0, ["prices"] = 0, ["stock"] = 0 });
    }

    [Fact]
    public async Task A_first_read_that_failed_and_is_tried_no_more_is_stale_for_stock_and_no_other_flow()
    {
        _erp.Offered = new ErpCapabilities(Products: false, Prices: false, Stock: true, Documents: true);
        _erp.Offering = () => throw new ConnectorFaultException("down");
        await ImportAsync();

        _clock.Advance(TimeSpan.FromHours(1));

        Read(Stale).ShouldBe(new() { ["products"] = 0, ["prices"] = 0, ["stock"] = 1 });
    }

    [Fact]
    public void Every_flow_is_stale_while_no_cycle_has_ever_run() =>
        Read(Stale).ShouldBe(new() { ["products"] = 1, ["prices"] = 1, ["stock"] = 1 });

    [Fact]
    public async Task Stock_whose_locations_could_never_be_read_is_stale_until_they_are()
    {
        _stock.Down = true;
        await ImportAsync();
        Read(Stale)["stock"].ShouldBe(0);

        _clock.Advance(new ImportOptions().StaleAfter(FlowKind.Stock) + TimeSpan.FromSeconds(1));
        await ImportAsync();
        Read(Stale)["stock"].ShouldBe(1);

        _stock.Down = false;
        _clock.Advance(FlowPace.RetryDelay);
        await ImportAsync();
        Read(Stale)["stock"].ShouldBe(0);
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM exchange.ImportFlows WHERE LocationId IS NOT NULL")).ShouldBe(1);
    }

    [Fact]
    public async Task Products_that_have_never_been_read_and_still_fail_are_stale()
    {
        _erp.Products = _ => FakeErp.Page("products-1", FakeErp.Product("MILK"));
        _catalog.Arriving = () => throw new HttpRequestException("down");
        TimeSpan step = new ImportOptions().StaleAfter(FlowKind.Products) / 2;
        await ImportAsync();

        // Tried again inside the age each time, as a flow that goes on failing is; a longer silence starts it over.
        for (int tries = 0; tries < 3; tries++)
        {
            _clock.Advance(step);
            await ImportAsync();
        }

        Read(Stale)["products"].ShouldBe(1);

        _catalog.Arriving = () => Task.CompletedTask;
        _clock.Advance(FlowPace.RetryDelay);
        await ImportAsync();
        Read(Stale)["products"].ShouldBe(0);
    }

    [Fact]
    public async Task A_first_read_that_keeps_starting_over_grows_older_until_it_ends()
    {
        // The second page is gone every time, so each try begins the read again from its first.
        _erp.Products = after => after is null
            ? new([FakeErp.Product("MILK")], "products-1", More: true)
            : null;
        TimeSpan step = new ImportOptions().StaleAfter(FlowKind.Products) / 2;

        for (int tries = 0; tries < 3; tries++)
        {
            await ImportAsync();
            _clock.Advance(step);
        }

        _erp.Asked.Count(asked => asked == "products after none").ShouldBeGreaterThan(1);
        Read(Stale)["products"].ShouldBe(1);
    }

    [Fact]
    public void A_flow_read_seldom_is_given_two_of_its_intervals()
    {
        ImportOptions seldom = new() { StockInterval = TimeSpan.FromHours(1) };

        seldom.StaleAfter(FlowKind.Stock).ShouldBe(TimeSpan.FromHours(2));
        seldom.StaleAfter(FlowKind.Prices).ShouldBe(TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task Refusals_are_counted_by_flow_a_locations_among_stocks()
    {
        _erp.Stock = (_, _) => FakeErp.StockPage("stock-1", FakeErp.Figure("NOBODY", 1m), FakeErp.Figure("NONE", 1m));

        await ImportAsync();

        Read(Refusals).ShouldBe(new() { ["products"] = 0, ["prices"] = 0, ["stock"] = 2 });
    }

    [Fact]
    public async Task A_packed_order_whose_documents_wait_on_inventory_is_overdue()
    {
        _stock.Down = true;
        await PackAsync();
        await ExportAsync();
        Read(Overdue)["order"].ShouldBe(0);

        _clock.Advance(Late);

        Read(Overdue).ShouldBe(new() { ["order"] = 1, ["document"] = 0, ["status"] = 0 });
    }

    [Fact]
    public async Task An_unsent_document_and_then_its_unsent_status_are_overdue_until_they_are_answered()
    {
        _erp.Answer = _ => throw new ConnectorFaultException("down");
        Guid order = await PackAsync();
        await ExportAsync();
        _clock.Advance(Late);
        Read(Overdue).ShouldBe(new() { ["order"] = 0, ["document"] = 1, ["status"] = 0 });

        _erp.Answer = _ => null;
        await RetryAsync();
        Read(Overdue).Values.ShouldAllBe(found => found == 0);

        await SendAsync(new RecordOrderCancelledCommand(new OrderId(order), _clock.GetUtcNow()));
        _clock.Advance(Late);
        Read(Overdue).ShouldBe(new() { ["order"] = 0, ["document"] = 0, ["status"] = 1 });

        await RetryAsync();
        Read(Overdue).Values.ShouldAllBe(found => found == 0);
    }

    [Fact]
    public async Task A_refused_document_is_counted_and_not_as_unsent()
    {
        _erp.Answer = _ => new SaleRefusal("unknown-batch", "There is no batch B9.");
        await PackAsync();
        await ExportAsync();
        _clock.Advance(Late);

        Read(Refused).ShouldBe(new() { [""] = 1 });
        Read(Overdue).Values.ShouldAllBe(found => found == 0);
    }

    [Theory]
    [InlineData(Stale)]
    [InlineData(Refusals)]
    [InlineData(Overdue)]
    [InlineData(Refused)]
    public void A_table_that_cannot_be_read_and_a_deployment_with_no_erp_report_nothing_and_not_a_zero(string gauge)
    {
        Read(gauge, new Unreadable(), on: true).ShouldBeEmpty();
        Read(gauge, _host.GetRequiredService<IExchangeStats>(), on: false).ShouldBeEmpty();
    }

    private Dictionary<string, int> Read(string gauge) =>
        Read(gauge, _host.GetRequiredService<IExchangeStats>(), on: true);

    /// <summary>The gauge's measurements by the value of their one tag, blank where it has none.</summary>
    private static Dictionary<string, int> Read(string gauge, IExchangeStats stats, bool on)
    {
        // The provider has to outlive the collection: a Meter disposed with its factory publishes nothing.
        using ServiceProvider provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory factory = provider.GetRequiredService<IMeterFactory>();
        _ = new ExchangeMetrics(factory, stats, new ExchangeSwitch(on), NullLogger<ExchangeMetrics>.Instance);

        // The same Meter the constructor used, since IMeterFactory caches by name.
        Meter mine = factory.Create(ExchangeMetrics.MeterName);
        bool found = false;
        Dictionary<string, int> measured = [];
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (!ReferenceEquals(instrument.Meter, mine) || instrument.Name != gauge)
                return;

            found = true;
            l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<int>(
            (_, value, tags, _) => measured.Add(tags.Length == 0 ? "" : (string)tags[0].Value!, value));
        listener.Start();
        listener.RecordObservableInstruments();

        found.ShouldBeTrue("an empty reading would otherwise be of no gauge at all");
        return measured;
    }

    private Task ImportAsync() =>
        _host.GetServices<IHostedService>().OfType<ImportWorker>().Single().RunOnceAsync(Ct);

    private async Task ExportAsync()
    {
        while (await _host.GetRequiredService<ExportCycle>().RunAsync(Ct))
        {
        }
    }

    /// <summary>A pass with the backoff over, which the database's clock keeps.</summary>
    private async Task RetryAsync()
    {
        await fixture.ExecuteAsync("UPDATE exchange.SaleLanes SET NextAttemptAt = SYSDATETIMEOFFSET()");
        await ExportAsync();
    }

    private async Task<Guid> PackAsync()
    {
        Guid order = Guid.CreateVersion7();
        PackedLine line = new(Milk, FakeStock.Shop, "C62", 1m, 1.29m, 0m, null, []);
        await SendAsync(
            new RecordOrderPackedCommand(
                new OrderId(order),
                new PackedSale(_clock.GetUtcNow(), "EUR", true, [line], [])));

        return order;
    }

    private async Task SendAsync(ICommand<Result> command)
    {
        await using AsyncServiceScope scope = _host.CreateAsyncScope();

        (await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(command, Ct)).IsSuccess
            .ShouldBeTrue();
    }

    private sealed class Unreadable : IExchangeStats
    {
        public IReadOnlyList<Counted> StaleFlows() => throw Down();

        public IReadOnlyList<Counted> OpenRefusals() => throw Down();

        public IReadOnlyList<Counted> OverdueSales() => throw Down();

        public int RefusedDocuments() => throw Down();

        private static InvalidOperationException Down() => new("The database is down.");
    }
}

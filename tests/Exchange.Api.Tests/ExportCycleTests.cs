using Common.Application;
using Exchange.Application.Connector;
using Exchange.Application.Flows.GetStatus;
using Exchange.Application.Neighbours;
using Exchange.Application.Sales;
using Exchange.Application.Sales.CloseDocument;
using Exchange.Application.Sales.GetDocuments;
using Exchange.Application.Sales.RecordOrderCancelled;
using Exchange.Application.Sales.RecordOrderPacked;
using Exchange.Application.Sales.RecordShipmentDelivered;
using Exchange.Application.Sales.ResendDocument;
using Exchange.Domain.Sales;
using Exchange.Infrastructure.Erp;
using Exchange.Infrastructure.Export;
using Exchange.Infrastructure.Import;
using Exchange.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>Sales over a real engine: what is sent when, under which number, and what each answer does (ADR-370).
/// </summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ExportCycleTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Second = Guid.Parse("0199e0a0-0000-7000-8000-000000000012");
    private static readonly Guid Warehouse = Guid.Parse("0199e0a0-0000-7000-8000-000000000013");
    private static readonly Guid Milk = Guid.Parse("0199e0a0-0000-7000-8000-000000000021");
    private static readonly Guid Unnamed = Guid.Parse("0199e0a0-0000-7000-8000-000000000022");

    private static readonly SaleRefusal No = new("unknown-batch", "There is no batch B9.");

    private readonly FakeErp _erp = new();
    private readonly FakeStock _stock = new();
    private readonly FakeTimeProvider _clock = new(FakeErp.AsOf.AddMinutes(-10));

    private ServiceProvider _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await NameAsync(Milk, "MILK");
        _host = ExchangingHost.Compose(fixture.ConnectionString, _clock, _erp, new FakeCatalog(), _stock);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task An_order_is_one_document_at_each_location_another_system_counts()
    {
        _stock.Locations.Add(new ExternalLocation(Second, "SHOP-2", Confirmed: true));
        Guid order = await PackAsync(Line(FakeStock.Shop, "B1"), Line(Second), Line(Warehouse));

        await DrainAsync();

        _erp.Posted.OrderBy(sent => sent.Code).Select(sent => (sent.Code, sent.Number, sent.Order.Value)).ShouldBe(
            [("SHOP-1", 1, order), ("SHOP-2", 1, order)]);
        FakeErp.Sale first = _erp.Posted.Single(sent => sent.Code == "SHOP-1");
        first.Content.Lines.ShouldHaveSingleItem().Batches.ShouldBe([new TakenBatch("B1", 1m)]);
        first.Content.Charges.Count.ShouldBe(1);
        _erp.Posted.Single(sent => sent.Code == "SHOP-2").Content.Charges.ShouldBeEmpty();

        await DrainAsync();
        _erp.Posted.Count.ShouldBe(2);
    }

    [Fact]
    public async Task An_order_no_external_location_filled_is_nobodys_document()
    {
        await PackAsync(Line(Warehouse));

        await DrainAsync();

        _erp.Posted.ShouldBeEmpty();
        (await StatusAsync()).OrdersWaiting.ShouldBe(0);
    }

    [Fact]
    public async Task Nothing_is_written_until_inventory_says_what_it_does_not_count()
    {
        _stock.Down = true;
        await PackAsync(Line(FakeStock.Shop));
        await DrainAsync();
        (await StatusAsync()).OrdersWaiting.ShouldBe(1);

        _stock.Down = false;
        await DrainAsync();

        _erp.Posted.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_fault_holds_the_locations_later_documents_and_no_other_locations()
    {
        _stock.Locations.Add(new ExternalLocation(Second, "SHOP-2", Confirmed: true));
        _erp.Answer = sent => sent.Code == "SHOP-1" ? throw new ConnectorFaultException("down") : null;
        await PackAsync(Line(FakeStock.Shop));
        await PackAsync(Line(FakeStock.Shop));
        await PackAsync(Line(Second));

        await DrainAsync();
        await DrainAsync();

        _erp.Posted.Where(sent => sent.Code == "SHOP-1").Select(sent => sent.Number).ShouldBe([1L]);
        _erp.Posted.Count(sent => sent.Code == "SHOP-2").ShouldBe(1);
        SalesStatus shop = (await StatusAsync()).Sales.Single(sales => sales.Code == "SHOP-1");
        shop.FailingSince.ShouldNotBeNull();
        (shop.Unsent, shop.LastNumber, shop.LastAnswered).ShouldBe((2, 2, null));

        _erp.Answer = _ => null;
        await fixture.ExecuteAsync("UPDATE exchange.SaleLanes SET NextAttemptAt = SYSDATETIMEOFFSET()");
        await DrainAsync();

        FakeErp.Sale[] sales = [.. _erp.Posted.Where(sent => sent.Code == "SHOP-1")];
        sales.Select(sent => sent.Number).ShouldBe([1L, 1, 2]);
        sales[1].Order.ShouldBe(sales[0].Order, "a number asked twice says the same");
        SalesStatus after = (await StatusAsync()).Sales.Single(s => s.Code == "SHOP-1");
        (after.Unsent, after.LastAnswered, after.FailingSince).ShouldBe((0, 2, null));
    }

    [Fact]
    public async Task Each_failure_in_a_row_doubles_the_wait_up_to_the_cap()
    {
        _erp.Answer = _ => throw new ConnectorFaultException("down");
        await PackAsync(Line(FakeStock.Shop));

        List<int> waits = [];
        for (int attempt = 0; attempt < SaleTurns.BackoffAttemptCap + 2; attempt++)
        {
            await DrainAsync();
            waits.Add(await fixture.ScalarAsync<int>(
                "SELECT Value = CAST(ROUND(DATEDIFF(millisecond, SYSDATETIMEOFFSET(), NextAttemptAt) / 5000.0, 0) " +
                "AS int) FROM exchange.SaleLanes"));
            await fixture.ExecuteAsync("UPDATE exchange.SaleLanes SET NextAttemptAt = SYSDATETIMEOFFSET()");
        }

        waits.ShouldBe([1, 2, 4, 8, 16, 32, 64, 64]);
    }

    [Fact]
    public async Task A_refused_document_steps_aside_and_is_sent_again_under_the_next_number_once()
    {
        _erp.Answer = sent => sent.Number == 1 ? No : null;
        await PackAsync(Line(FakeStock.Shop, "B9"));
        await PackAsync(Line(FakeStock.Shop));

        await DrainAsync();

        _erp.Posted.Select(sent => sent.Number).ShouldBe([1L, 2]);
        RefusedDocumentDto refused = (await RefusedAsync()).ShouldHaveSingleItem();
        (refused.Number, refused.Accepted, refused.Reason, refused.Message)
            .ShouldBe((1, false, No.Reason, No.Message));
        (await StatusAsync()).Sales.ShouldHaveSingleItem().OpenRefusals.ShouldBe(1);

        ResentDocument again = (await SendAsync(new ResendDocumentCommand(refused.DocumentId))).Value;
        ResentDocument repeated = (await SendAsync(new ResendDocumentCommand(refused.DocumentId))).Value;
        await DrainAsync();

        again.Number.ShouldBe(3);
        repeated.ShouldBe(again);
        _erp.Posted.Select(sent => sent.Number).ShouldBe([1L, 2, 3]);
        _erp.Posted[2].Order.ShouldBe(_erp.Posted[0].Order);
        (await RefusedAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_product_with_no_external_identifier_is_not_sent_until_it_has_one()
    {
        await PackAsync(Line(FakeStock.Shop) with { ProductId = Unnamed });
        await DrainAsync();

        _erp.Posted.ShouldBeEmpty();
        RefusedDocumentDto refused = (await RefusedAsync()).ShouldHaveSingleItem();
        refused.Reason.ShouldBe(SaleRefusal.ProductUnknown);
        (await StatusAsync()).Sales.ShouldHaveSingleItem().LastAnswered.ShouldBeNull("nobody was asked");
        (await SendAsync(new ResendDocumentCommand(refused.DocumentId))).Error.ShouldBe(SaleErrors.ProductUnknown);

        await NameAsync(Unnamed, "KETTLE");
        (await SendAsync(new ResendDocumentCommand(refused.DocumentId))).IsSuccess.ShouldBeTrue();
        await DrainAsync();

        _erp.Posted.ShouldHaveSingleItem().Content.Lines[0].ExternalId.ShouldBe("KETTLE");
    }

    [Fact]
    public async Task What_became_of_an_order_follows_its_document_in_the_order_it_happened()
    {
        Guid order = await PackAsync(Line(FakeStock.Shop));
        await CancelAsync(order, _clock.GetUtcNow().AddHours(2));
        (await SendAsync(new RecordShipmentDeliveredCommand(new OrderId(order), _clock.GetUtcNow().AddHours(1))))
            .IsSuccess.ShouldBeTrue();
        await DrainAsync();
        _erp.Posted.ShouldBeEmpty("it was cancelled before its documents were written");

        Guid sold = await PackAsync(Line(FakeStock.Shop));
        await DrainAsync();
        await CancelAsync(sold, _clock.GetUtcNow().AddHours(2));
        await SendAsync(new RecordShipmentDeliveredCommand(new OrderId(sold), _clock.GetUtcNow().AddHours(1)));
        await DrainAsync();

        _erp.Statuses.ShouldBe(
        [
            ("SHOP-1", 1, SaleStatus.Delivered, _clock.GetUtcNow().AddHours(1)),
            ("SHOP-1", 1, SaleStatus.Cancelled, _clock.GetUtcNow().AddHours(2))
        ]);
    }

    [Fact]
    public async Task A_refused_status_is_a_persons_to_close_and_no_reason_to_send_the_sale_again()
    {
        _erp.AnswerStatus = _ => new SaleRefusal("unknown-document", null);
        Guid order = await PackAsync(Line(FakeStock.Shop));
        await SendAsync(new RecordShipmentDeliveredCommand(new OrderId(order), _clock.GetUtcNow()));
        await DrainAsync();

        _erp.Statuses.Count.ShouldBe(1);
        RefusedDocumentDto refused = (await RefusedAsync()).ShouldHaveSingleItem();
        refused.Accepted.ShouldBeTrue();
        (await SendAsync(new ResendDocumentCommand(refused.DocumentId))).Error.ShouldBe(SaleErrors.NotRefused);

        (await SendAsync(new CloseDocumentCommand(refused.DocumentId))).IsSuccess.ShouldBeTrue();
        (await RefusedAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_order_is_settled_with_the_last_page_of_the_first_figures_that_count_it()
    {
        Guid first = await PackAsync(Line(FakeStock.Shop));
        await PackAsync(Line(FakeStock.Shop));
        await DrainAsync();

        _erp.Stock = (after, _) => after is null
            ? FakeErp.StockPage("p2") with { More = true, DocumentsThrough = 1 }
            : FakeErp.StockPage("s1") with { DocumentsThrough = 1 };
        await ImportAsync();

        _stock.Pages.Count.ShouldBe(2);
        _stock.Pages[0].Settled.ShouldBeEmpty("the rest of the figures are not there yet");
        _stock.Pages[1].Settled.ShouldBe([first]);
        (await StatusAsync()).Sales.ShouldHaveSingleItem().CountedThrough.ShouldBe(1);

        _erp.Stock = (_, _) => FakeErp.StockPage("s2") with { DocumentsThrough = 1 };
        await ImportAsync(TimeSpan.FromMinutes(1));
        _stock.Pages[2].Settled.ShouldBeEmpty("Inventory was told once");
    }

    [Fact]
    public async Task An_order_inventory_was_not_told_of_is_named_again()
    {
        Guid order = await PackAsync(Line(FakeStock.Shop));
        await DrainAsync();
        _erp.Stock = (_, _) => FakeErp.StockPage("s1") with { DocumentsThrough = 1 };
        _stock.Arriving = () => throw new HttpRequestException("Inventory is down.");
        await ImportAsync();

        _stock.Arriving = () => { };
        await ImportAsync(TimeSpan.FromMinutes(1));

        _stock.Pages.ShouldHaveSingleItem().Settled.ShouldBe([order]);
    }

    [Fact]
    public async Task A_closed_document_is_settled_only_by_figures_read_after_the_close()
    {
        _erp.Answer = _ => No;
        Guid order = await PackAsync(Line(FakeStock.Shop));
        await DrainAsync();
        Guid document = (await RefusedAsync()).ShouldHaveSingleItem().DocumentId;
        _erp.Stock = (_, _) => FakeErp.StockPage("s") with { DocumentsThrough = 9, AsOf = _clock.GetUtcNow() };
        await ImportAsync();
        _stock.Pages[^1].Settled.ShouldBeEmpty("a refused sale is in no figure");

        await SendAsync(new CloseDocumentCommand(document));
        DateTimeOffset closed = _clock.GetUtcNow();
        _erp.Stock = (_, _) => FakeErp.StockPage("s") with { AsOf = closed };
        await ImportAsync(TimeSpan.FromMinutes(1));
        _stock.Pages[^1].Settled.ShouldBeEmpty();

        _erp.Stock = (_, _) => FakeErp.StockPage("s") with { AsOf = closed.AddSeconds(1) };
        await ImportAsync(TimeSpan.FromMinutes(1));
        _stock.Pages[^1].Settled.ShouldBe([order]);
    }

    [Fact]
    public async Task A_document_closed_during_a_read_waits_for_the_next_whatever_the_source_s_clock_says()
    {
        _erp.Answer = _ => No;
        Guid order = await PackAsync(Line(FakeStock.Shop));
        await DrainAsync();
        Guid document = (await RefusedAsync()).ShouldHaveSingleItem().DocumentId;

        // The read stops after its first page, and the close comes before it goes on.
        _erp.Stock = (after, _) => after is null
            ? FakeErp.StockPage("p2") with { More = true }
            : throw new HttpRequestException("The connector is down.");
        await ImportAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));
        await SendAsync(new CloseDocumentCommand(document));

        DateTimeOffset fast = _clock.GetUtcNow().AddHours(1);
        _erp.Stock = (_, _) => FakeErp.StockPage("s") with { AsOf = fast };
        await ImportAsync(TimeSpan.FromMinutes(1));
        _stock.Pages.Count.ShouldBe(2);
        _stock.Pages[^1].Settled.ShouldBeEmpty("the read began before the close");

        await ImportAsync(TimeSpan.FromMinutes(1));
        _stock.Pages[^1].Settled.ShouldBe([order]);
    }

    [Fact]
    public async Task A_number_the_source_has_counted_is_never_given_again()
    {
        _erp.Stock = (_, _) => FakeErp.StockPage("s") with { DocumentsThrough = 41 };
        await ImportAsync();

        await PackAsync(Line(FakeStock.Shop));
        await DrainAsync();

        _erp.Posted.ShouldHaveSingleItem().Number.ShouldBe(42);
    }

    [Fact]
    public async Task An_answer_that_outlived_its_turn_moves_nothing()
    {
        _erp.Answering = () => fixture.ExecuteAsync(
            "UPDATE exchange.SaleLanes SET LockedUntil = DATEADD(minute, 1, SYSDATETIMEOFFSET())");
        await PackAsync(Line(FakeStock.Shop));

        await DrainAsync();

        _erp.Posted.Count.ShouldBe(1);
        (await StatusAsync()).Sales.ShouldHaveSingleItem().Unsent.ShouldBe(1);

        _erp.Answering = () => Task.CompletedTask;
        // In the past, since a lease that ends on the claim's own clock tick has not lapsed yet.
        await fixture.ExecuteAsync(
            "UPDATE exchange.SaleLanes SET LockedUntil = DATEADD(second, -1, SYSDATETIMEOFFSET())");
        await DrainAsync();

        _erp.Posted.Select(sent => sent.Number).ShouldBe([1L, 1]);
        (await StatusAsync()).Sales.ShouldHaveSingleItem().Unsent.ShouldBe(0);
    }

    [Fact]
    public async Task A_turn_with_nothing_left_to_send_is_given_back_at_once()
    {
        _erp.Offering = () => fixture.ExecuteAsync("UPDATE exchange.SaleDocuments SET State = 'Accepted'");
        await PackAsync(Line(FakeStock.Shop));

        await DrainAsync();

        _erp.Posted.ShouldBeEmpty();
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM exchange.SaleLanes WHERE LockedUntil IS NULL AND Attempts = 0")).ShouldBe(1);
    }

    [Fact]
    public async Task A_connector_that_takes_no_documents_is_sent_none()
    {
        _erp.Offered = _erp.Offered with { Documents = false };
        await PackAsync(Line(FakeStock.Shop));

        await DrainAsync();

        _erp.Posted.ShouldBeEmpty();
        (await StatusAsync()).Sales.ShouldHaveSingleItem().FailingSince.ShouldNotBeNull();
    }

    [Fact]
    public async Task More_orders_than_a_pass_takes_are_all_written_in_the_order_they_were_packed()
    {
        List<Guid> packed = [];
        for (int i = 0; i <= ExportCycle.OrdersAPass; i++)
            packed.Add(await PackAsync(Line(FakeStock.Shop)));

        await DrainAsync();

        _erp.Posted.Select(sent => sent.Order.Value).ShouldBe(packed);
        _erp.Posted.Select(sent => sent.Number).ShouldBe(Enumerable.Range(1, packed.Count).Select(n => (long)n));
    }

    [Fact]
    public void A_turns_two_calls_end_inside_its_lease() =>
        (ErpHop.TotalRequestTimeout * 2).ShouldBeLessThan(TimeSpan.FromSeconds(SaleTurns.LeaseSeconds));

    private static PackedLine Line(Guid location, string? batch = null) =>
        new(Milk, location, "C62", 1m, 1.29m, 0m, null, batch is null ? [] : [new TakenBatch(batch, 1m)]);

    private async Task<Guid> PackAsync(params PackedLine[] lines)
    {
        // Two packed at one moment have no order between them.
        _clock.Advance(TimeSpan.FromSeconds(1));
        Guid order = Guid.CreateVersion7();
        PackedSale sale = new(_clock.GetUtcNow(), "EUR", true, lines, [new SaleCharge("delivery", 5m, 0m, null)]);
        (await SendAsync(new RecordOrderPackedCommand(new OrderId(order), sale))).IsSuccess.ShouldBeTrue();

        return order;
    }

    private async Task CancelAsync(Guid order, DateTimeOffset at) =>
        (await SendAsync(new RecordOrderCancelledCommand(new OrderId(order), at))).IsSuccess.ShouldBeTrue();

    /// <summary>Passes until one finds nothing to do at once, as the worker runs them.</summary>
    private async Task DrainAsync()
    {
        ExportCycle cycle = _host.GetRequiredService<ExportCycle>();
        while (await cycle.RunAsync(Ct))
        {
        }
    }

    private async Task ImportAsync(TimeSpan later = default)
    {
        _clock.Advance(later);
        await _host.GetServices<IHostedService>().OfType<ImportWorker>().Single().RunOnceAsync(Ct);
    }

    private Task NameAsync(Guid product, string externalId) =>
        fixture.ExecuteAsync(
            "INSERT INTO exchange.KnownProducts (ExternalId, ProductId, ShelfLifeMarginDays) VALUES ({0}, {1}, 0)",
            externalId,
            product);

    private async Task<IReadOnlyList<RefusedDocumentDto>> RefusedAsync() =>
        (await QueryAsync(new GetRefusedDocumentsQuery(null, 50))).Items;

    private Task<ExchangeStatus> StatusAsync() => QueryAsync(new GetStatusQuery());

    private async Task<TResult> QueryAsync<TResult>(IQuery<TResult> query)
    {
        await using AsyncServiceScope scope = _host.CreateAsyncScope();

        return await scope.ServiceProvider.GetRequiredService<IDispatcher>().QueryAsync(query, Ct);
    }

    private async Task<TResult> SendAsync<TResult>(ICommand<TResult> command)
    {
        await using AsyncServiceScope scope = _host.CreateAsyncScope();

        return await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(command, Ct);
    }
}

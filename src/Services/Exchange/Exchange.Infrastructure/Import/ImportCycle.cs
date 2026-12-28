using Common.Application;
using Exchange.Application.Connector;
using Exchange.Application.Flows;
using Exchange.Application.Flows.RecordFailure;
using Exchange.Application.Flows.RecordPage;
using Exchange.Application.Neighbours;
using Exchange.Domain.Flows;
using Exchange.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Exchange.Infrastructure.Import;

/// <summary>One pass over the flows that are due: products, then prices, then each location's stock (ADR-368).
/// </summary>
/// <remarks>Every call is outside a unit of work (§6.3). A page handed over whose cursor was not written is handed
/// over again, which every import takes as it took the first.</remarks>
internal sealed class ImportCycle(
    ImportLease lease,
    ImportState state,
    IErpConnector connector,
    CataloguePages catalogue,
    StockPages stockPages,
    IStockImports stock,
    IDispatcher dispatcher,
    ImportMetrics metrics,
    IOptions<ImportOptions> options,
    TimeProvider clock,
    ILogger<ImportCycle> log)
{
    /// <summary>One page, read and handed over; past it the page has failed. Inside
    /// <see cref="ImportLease.LeaseSeconds"/>.</summary>
    internal static readonly TimeSpan PageBudget = TimeSpan.FromSeconds(150);

    /// <summary>What one flow may take of a cycle before the next has its turn; its read goes on in the next cycle.
    /// </summary>
    /// <remarks>A connector whose cursors never end would otherwise hold the lease for good.</remarks>
    internal static readonly TimeSpan FlowTurn = TimeSpan.FromMinutes(5);

    private static readonly Action<ILogger, string, Exception?> PageFailed =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(1, nameof(PageFailed)),
            "A page of {Flow} was not imported; it is asked for again.");

    private static readonly Action<ILogger, string, Exception?> CursorLost =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(2, nameof(CursorLost)),
            "The connector no longer holds the read of {Flow} under way; everything is read again.");

    private static readonly Action<ILogger, Exception?> LocationsUnread =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(3, nameof(LocationsUnread)),
            "Inventory did not say which locations another system counts; no stock was imported.");

    private readonly Guid _holder = Guid.CreateVersion7();

    private ErpCapabilities? _capabilities;

    public async Task RunAsync(CancellationToken ct)
    {
        if (!await lease.TakeAsync(_holder, ct))
            return;

        try
        {
            await RunFlowsAsync(ct);
        }
        finally
        {
            // Not the pass's token: a host that stops hands the next one the imports rather than a lease to wait out.
            await lease.ReleaseAsync(_holder, CancellationToken.None);
        }
    }

    private async Task RunFlowsAsync(CancellationToken ct)
    {
        if (!await RunFlowAsync(ImportTarget.Products, offered => offered.Products, catalogue.ProductsAsync, ct))
            return;

        if (!await RunFlowAsync(ImportTarget.Prices, offered => offered.Prices, catalogue.PricesAsync, ct))
            return;

        if (await LocationsAsync(ct) is not { } locations)
            return;

        await state.ForgetOthersAsync(locations.Select(location => location.LocationId), ct);
        foreach (ExternalLocation location in locations)
        {
            bool held = await RunFlowAsync(
                ImportTarget.Stock(location.LocationId),
                offered => offered.Stock,
                (read, token) => stockPages.StockAsync(location, read, token),
                ct,
                unconfirmed: !location.Confirmed);
            if (!held)
                return;
        }
    }

    /// <summary>The locations to read for; null, with each stock flow failing, where Inventory did not say.</summary>
    private async Task<IReadOnlyList<ExternalLocation>?> LocationsAsync(CancellationToken ct)
    {
        try
        {
            return await stock.GetExternalLocationsAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LocationsUnread(log, e);
        }

        // One of no location where none is known, so that stock which could never be read is no silence (§13.6).
        IReadOnlyList<Guid> known = await state.StockLocationsAsync(ct);
        IEnumerable<ImportTarget> failed = known.Count > 0
            ? known.Select(ImportTarget.Stock)
            : [ImportTarget.UnnamedStock];
        FlowPace pace = options.Value.PaceOf(FlowKind.Stock);
        foreach (ImportTarget target in failed)
        {
            Result recorded = await dispatcher.SendAsync(
                new RecordFailureCommand(_holder, target, pace, CursorLost: false),
                ct);
            if (recorded.IsFailure)
                break;
        }

        return null;
    }

    /// <summary>Reads a flow to its end, or until a page fails or its turn is over.</summary>
    /// <returns>Whether the lease is still this cycle's.</returns>
    private async Task<bool> RunFlowAsync(
        ImportTarget target,
        Func<ErpCapabilities, bool> isOffered,
        Func<FlowRead, CancellationToken, Task<HandedPage?>> handAsync,
        CancellationToken ct,
        bool unconfirmed = false)
    {
        FlowPace pace = options.Value.PaceOf(target.Kind);
        long started = clock.GetTimestamp();

        while (true)
        {
            // Before each page, so the lease outlasts every call the page makes.
            if (!await lease.TakeAsync(_holder, ct))
                return false;

            ImportFlow flow = await state.FlowAsync(target.Flow, target.Kind, target.LocationId, ct);
            if (flow.NextRead(clock.GetUtcNow(), pace, unconfirmed) is not { } read)
                return true;

            (PageEnd end, bool recorded) = await RunPageAsync(target, isOffered, handAsync, pace, read, ct);
            if (!recorded)
                return false;
            if (end is not PageEnd.Taken || clock.GetElapsedTime(started) >= FlowTurn)
                return true;

            // Its final page confirms the location, which the read this cycle began with cannot say.
            unconfirmed = false;
        }
    }

    private async Task<(PageEnd End, bool Recorded)> RunPageAsync(
        ImportTarget target,
        Func<ErpCapabilities, bool> isOffered,
        Func<FlowRead, CancellationToken, Task<HandedPage?>> handAsync,
        FlowPace pace,
        FlowRead read,
        CancellationToken ct)
    {
        long started = clock.GetTimestamp();
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(PageBudget);

        HandedPage? page;
        try
        {
            // Asked once a cycle, and inside the try: a connector that is down fails the flow that found it so.
            _capabilities ??= await connector.GetCapabilitiesAsync(budget.Token);
            if (!isOffered(_capabilities) || await WaitsForProductsAsync(target, _capabilities, ct))
                return (PageEnd.Failed, true);

            page = await handAsync(read, budget.Token);

            // A page that leads back to itself would hold the cycle for good.
            if (page is { More: true } && page.Next == read.After)
                throw new ConnectorFaultException("The connector answered a page whose next is the page itself.");
        }
        // Anything, since one flow's fault stops no other, and the token rather than the type: the budget throws the
        // same type a stop does.
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            PageFailed(log, target.Flow.Value, e);
            return await FailAsync(target, pace, PageEnd.Failed, started, ct);
        }

        if (page is null)
        {
            CursorLost(log, target.Flow.Value, null);
            return await FailAsync(target, pace, PageEnd.CursorLost, started, ct);
        }

        Result recorded;
        try
        {
            recorded = await dispatcher.SendAsync(
                new RecordPageCommand(
                    _holder,
                    target,
                    read,
                    pace,
                    page.Next,
                    page.More,
                    page.ReadId,
                    page.Refused,
                    page.Accepted,
                    page.Products,
                    page.Counted),
                ct);
        }
        // A page its own rows cannot hold is this flow's fault too, and would else end every cycle before the next.
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            PageFailed(log, target.Flow.Value, e);
            return await FailAsync(target, pace, PageEnd.Failed, started, ct);
        }

        if (recorded.IsFailure)
            return (PageEnd.Failed, false);

        metrics.Ended(target.Kind, PageEnd.Taken, clock.GetElapsedTime(started));
        metrics.Handed(
            target.Kind,
            page.Accepted.Count - page.Unchanged,
            page.Unchanged,
            page.Refused.Count);
        return (PageEnd.Taken, true);
    }

    private async Task<(PageEnd End, bool Recorded)> FailAsync(
        ImportTarget target,
        FlowPace pace,
        PageEnd end,
        long started,
        CancellationToken ct)
    {
        metrics.Ended(target.Kind, end, clock.GetElapsedTime(started));
        Result recorded = await dispatcher.SendAsync(
            new RecordFailureCommand(_holder, target, pace, CursorLost: end is PageEnd.CursorLost),
            ct);

        return (end, recorded.IsSuccess);
    }

    // Until every product has been read once, a price or a figure would be refused for want of its product, and a
    // snapshot of refusals would confirm a location that holds nothing.
    private async Task<bool> WaitsForProductsAsync(
        ImportTarget target,
        ErpCapabilities offered,
        CancellationToken ct)
    {
        if (target.Kind is FlowKind.Products || !offered.Products)
            return false;

        ImportFlow products = await state.FlowAsync(FlowKey.Products, FlowKind.Products, null, ct);
        return products.LastFullAt is null;
    }
}

using Common.Application;
using Exchange.Application.Connector;
using Exchange.Application.Neighbours;
using Exchange.Application.Sales.RecordAnswer;
using Exchange.Application.Sales.WriteDocuments;
using Exchange.Domain.Sales;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Exchange.Infrastructure.Export;

/// <summary>One pass over the sales: the documents of what was packed, then one call for each location that has
/// something to send (ADR-370).</summary>
/// <remarks>Every call is outside a unit of work (§6.3), and one whose answer was not written is made again under its
/// number, which the source answers as it did the first (ADR-367).</remarks>
internal sealed class ExportCycle(
    IServiceScopeFactory scopes,
    SaleTurns turns,
    ExportMetrics metrics,
    TimeProvider clock,
    ILogger<ExportCycle> log)
{
    internal const int OrdersAPass = 20;

    private static readonly Action<ILogger, Exception?> LocationsUnread =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(1, nameof(LocationsUnread)),
            "Inventory did not say which locations another system counts; no document was written.");

    private static readonly Action<ILogger, Guid, Exception?> NotWritten =
        LoggerMessage.Define<Guid>(
            LogLevel.Error,
            new EventId(2, nameof(NotWritten)),
            "The documents of order {OrderId} were not written; the next pass tries again.");

    private static readonly Action<ILogger, string, Exception?> NotSent =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(3, nameof(NotSent)),
            "Nothing was sent for location {Code}; it backs off, and its later documents wait.");

    private static readonly Action<ILogger, long, string, string, Exception?> Refused =
        LoggerMessage.Define<long, string, string>(
            LogLevel.Error,
            new EventId(4, nameof(Refused)),
            "Document {Number} of location {Code}, or a status of it, was refused as {Reason}; a person has to act.");

    /// <returns>Whether the next pass may find work at once.</returns>
    public async Task<bool> RunAsync(CancellationToken ct)
    {
        bool written = await WriteAsync(ct);

        IReadOnlyList<SaleTurn> claimed = await turns.ClaimAsync(ct);
        if (claimed.Count == 0)
            return written;

        bool offered = await OfferedAsync(claimed, ct);
        bool[] answered = await Task.WhenAll(claimed.Select(turn => TakeTurnAsync(turn, offered, ct)));

        return written || answered.Contains(true);
    }

    /// <returns>Whether as many were written as a pass takes, so that more may wait.</returns>
    private async Task<bool> WriteAsync(CancellationToken ct)
    {
        await using AsyncServiceScope read = scopes.CreateAsyncScope();
        IReadOnlyList<OrderId> waiting =
            await read.ServiceProvider.GetRequiredService<ExportState>().WaitingAsync(OrdersAPass, ct);
        if (waiting.Count == 0)
            return false;

        IReadOnlyList<ExternalLocation> counted;
        try
        {
            counted = await read.ServiceProvider.GetRequiredService<IStockImports>().GetExternalLocationsAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LocationsUnread(log, e);
            return false;
        }

        int written = 0;
        foreach (OrderId order in waiting)
        {
            // A scope an order, so one that throws hands the next none of its tracked state.
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            try
            {
                await scope.ServiceProvider
                    .GetRequiredService<IDispatcher>()
                    .SendAsync(new WriteDocumentsCommand(order, counted), ct);
                written++;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                NotWritten(log, order.Value, e);
            }
        }

        return written == OrdersAPass;
    }

    /// <summary>Whether the connector takes documents now: one it does not offer is never sent (ADR-367).</summary>
    private async Task<bool> OfferedAsync(IReadOnlyList<SaleTurn> claimed, CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        try
        {
            return (await scope.ServiceProvider.GetRequiredService<IErpConnector>().GetCapabilitiesAsync(ct)).Documents;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            NotSent(log, claimed[0].Code, e);
            return false;
        }
    }

    /// <returns>Whether the source answered and the answer was written.</returns>
    private async Task<bool> TakeTurnAsync(SaleTurn turn, bool offered, CancellationToken ct)
    {
        if (!offered)
        {
            await turns.BackOffAsync(turn, ct);
            return false;
        }

        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        try
        {
            return await SendAsync(scope.ServiceProvider, turn, ct);
        }
        // Anything, since one location's fault stops no other.
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            NotSent(log, turn.Code, e);
            await turns.BackOffAsync(turn, ct);
            return false;
        }
    }

    private async Task<bool> SendAsync(IServiceProvider services, SaleTurn turn, CancellationToken ct)
    {
        if (await services.GetRequiredService<ExportState>().NextAsync(turn.LocationId, ct) is not { } document)
        {
            // Another host was answered for the last of it as this one claimed: a claim reads a snapshot (ADR-185).
            await turns.ReleaseAsync(turn, ct);
            return false;
        }

        DateTimeOffset? statusAt = document.State is DocumentState.Queued ? null : document.NextStatusAt;
        SaleRefusal? refusal = await CallAsync(services.GetRequiredService<IErpConnector>(), turn, document, ct);

        Result recorded = await services.GetRequiredService<IDispatcher>().SendAsync(
            new RecordAnswerCommand(turn.LocationId, turn.LockedUntil, document.Id, statusAt, refusal),
            ct);

        // The turn lapsed meanwhile, and the host that has it now will be given the same answer.
        if (recorded.IsFailure)
            return false;

        if (refusal is not null)
            Refused(log, document.Number, turn.Code, refusal.Reason, null);
        return true;
    }

    private async Task<SaleRefusal?> CallAsync(
        IErpConnector connector,
        SaleTurn turn,
        SaleDocument document,
        CancellationToken ct)
    {
        long started = clock.GetTimestamp();
        string outcome = "failed";
        bool status = document.State is not DocumentState.Queued;
        try
        {
            SaleRefusal? refusal = document is { NextStatus: { } next, NextStatusAt: { } at } && status
                ? await connector.PutStatusAsync(turn.Code, document.Number, next, at, ct)
                : await connector.PutDocumentAsync(turn.Code, document.Number, document.Order, document.Content, ct);
            outcome = refusal is null ? "taken" : "refused";

            return refusal;
        }
        finally
        {
            metrics.Ended(status, outcome, clock.GetElapsedTime(started));
        }
    }
}

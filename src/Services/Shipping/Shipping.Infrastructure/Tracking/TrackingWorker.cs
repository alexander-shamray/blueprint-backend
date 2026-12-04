using System.Diagnostics;
using Common.Application;
using Common.Infrastructure.Switching;
using Common.Infrastructure.Tracing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shipping.Application.Carrier;
using Shipping.Application.Tracking;
using Shipping.Domain.Shipments;
using Shipping.Infrastructure.Carrier;

namespace Shipping.Infrastructure.Tracking;

/// <summary>Asks the carrier what has happened to each booked shipment and applies the answer.</summary>
/// <remarks>
/// <see cref="Fulfilment.FulfilmentWorker"/>'s shape, a second loop rather than a branch, since the two are
/// paced by different things.
/// </remarks>
public sealed class TrackingWorker(
    IServiceScopeFactory scopes,
    ILogger<TrackingWorker> log,
    IOptions<CarrierPacingOptions> pacing,
    TimeProvider clock,
    TrackingSignal wake,
    OperatorSwitches? switches = null) : SwitchedPollingWorker(switches)
{
    // Written by the timer's pass alone, never by ProcessBatchAsync, which tests run side by side.
    private bool _passClaimed;

    /// <summary>The name an operator lists to switch the carrier poll off (ADR-113).</summary>
    public const string Name = "tracking-worker";

    /// <summary>Carrier calls one pass has in flight by default; fewer than the outbox's, each a round trip.</summary>
    /// <remarks><see cref="CarrierPacingOptions"/> carries the batch a host runs on (ADR-157).</remarks>
    public const int ClaimBatchSize = 20;

    /// <summary>By default above <c>CarrierHop.TotalRequestTimeout</c>, so a row in flight is not re-claimed.</summary>
    /// <remarks>Not <see cref="Fulfilment.FulfilmentWorker.LeaseSeconds"/>: each bounds its own hops.</remarks>
    public const int LeaseSeconds = 45;

    /// <summary>ADR-054's tracking age, measured from <c>Shipment.CreatedAt</c>: a ceiling past any delivery.</summary>
    public static readonly TimeSpan GiveUpAge = TimeSpan.FromDays(90);

    // CA1848 (ADR-019), the shape §9.4's dispatcher takes.
    private static readonly Action<ILogger, Exception?> ClaimFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(1, nameof(ClaimFailed)),
            "Tracking claim failed; retrying next tick.");

    private static readonly Action<ILogger, Guid, Guid, int, Exception?> PollFailed =
        LoggerMessage.Define<Guid, Guid, int>(
            LogLevel.Warning,
            new EventId(2, nameof(PollFailed)),
            "Tracking poll for shipment {ShipmentId} of order {OrderId} failed; attempt {Attempt}, backing off.");

    private static readonly Action<ILogger, Guid, Guid, TimeSpan, Exception?> Abandoned =
        LoggerMessage.Define<Guid, Guid, TimeSpan>(
            LogLevel.Warning,
            new EventId(3, nameof(Abandoned)),
            "Shipment {ShipmentId} of order {OrderId} was not delivered within its tracking age of {GiveUpAge}; " +
            "it is abandoned and no longer polled.");

    private static readonly Action<ILogger, Guid, Guid, Exception?> BackOffFailed =
        LoggerMessage.Define<Guid, Guid>(
            LogLevel.Error,
            new EventId(4, nameof(BackOffFailed)),
            "Backing off shipment {ShipmentId} of order {OrderId} failed; it is polled again when its lease lapses.");

    public override string SwitchName => Name;

    // Shorter than the poll interval, since NextPollAt falls part-way into a tick; it bounds how late a row is.
    protected override TimeSpan PassInterval => pacing.Value.TrackingTick;

    protected override IPassWake Wake => wake;

    // Any claim, as the fulfilment pass has it: a batch a tick is the carrier's pace (ADR-157, ADR-233).
    protected override bool PassStalled => _passClaimed;

    protected override TimeProvider TimerClock => clock;

    protected override async Task RunPassAsync(CancellationToken stoppingToken)
    {
        // Before the claim, so a pass whose claim throws does not leave the last pass's answer standing.
        _passClaimed = false;
        _passClaimed = (await PassAsync(stoppingToken)).Claimed > 0;
    }

    protected override void OnPassFailed(Exception exception) => ClaimFailed(log, exception);

    /// <summary>One claim-and-poll pass, public so tests drive it rather than race a timer (§12.4).</summary>
    public async Task<int> ProcessBatchAsync(CancellationToken ct) => (await PassAsync(ct)).Applied;

    private async Task<(int Claimed, int Applied)> PassAsync(CancellationToken ct)
    {
        await using AsyncServiceScope claimScope = scopes.CreateAsyncScope();

        TrackingClaims claims = claimScope.ServiceProvider.GetRequiredService<TrackingClaims>();

        // On the stop's token, as the rows are: a stop between the lease's commit and its read holds the batch for
        // LeaseSeconds, the cost a stop already puts on every row it cuts short, and nothing is lost.
        IReadOnlyList<TrackingWork> claimed = await claims.ClaimAsync(ct);

        // Every row at once, so a pass lasts one hop and the lease bounds it; WhenAll, so one row's fault
        // leaves the others to finish and still reaches ExecuteAsync.
        bool[] applied = await Task.WhenAll(claimed.Select(work => PollOrBackOffAsync(claims, work, ct)));

        return (claimed.Count, applied.Count(isApplied => isApplied));
    }

    private async Task<bool> PollOrBackOffAsync(TrackingClaims claims, TrackingWork work, CancellationToken ct)
    {
        // Linked, not parented as the booking is: a poll repeats for the shipment's life, most find nothing, and as
        // children they would stretch the order's trace to the delivery. The link still joins the despatch (§9.4).
        using Activity? span = new StagedTrace(work.TraceParent, work.TraceState).StartLinked("shipment track");
        span?.SetTag("shipping.shipment.id", work.Id);

        try
        {
            return await PollAsync(work, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            span?.SetStatus(ActivityStatusCode.Error);

            // Logged before the backoff is written, so a database fault in FailAsync cannot hide the carrier's.
            PollFailed(log, work.Id, work.OrderId, work.PollAttempts + 1, ex);

            // Its own catch, so a database fault here is named as the backoff's rather than the claim's.
            try
            {
                await claims.FailAsync(work.Id, work.LockedUntil, ct);
            }
            catch (Exception backOff) when (!ct.IsCancellationRequested)
            {
                BackOffFailed(log, work.Id, work.OrderId, backOff);
            }

            return false;
        }
    }

    /// <summary>One shipment's page, read outside any transaction and applied inside one.</summary>
    private async Task<bool> PollAsync(TrackingWork work, CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        IDispatcher dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();

        // Asked before the carrier is, so a carrier that never answers cannot hold an address past the age (ADR-054).
        if (scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow() - work.CreatedAt >= GiveUpAge)
        {
            Result abandoned = await dispatcher.SendAsync(
                new AbandonShipmentCommand(new ShipmentId(work.Id), work.LockedUntil),
                ct);

            if (abandoned.IsSuccess)
                Abandoned(log, work.Id, work.OrderId, GiveUpAge, null);

            return abandoned.IsSuccess;
        }

        IReadOnlyList<CarrierEvent> page = await scope.ServiceProvider
            .GetRequiredService<ICarrierGateway>()
            .GetEventsAsync(work.CarrierReference, ct);

        DateTimeOffset nextPollAt =
            scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow() +
            pacing.Value.TrackingPollInterval;

        // The command releases the claim through Shipment.PollApplied, in the commit that applied the page.
        Result result = await dispatcher.SendAsync(
            new ApplyTrackingPageCommand(new ShipmentId(work.Id), page, nextPollAt, work.LockedUntil),
            ct);

        // A refusal rolled the unit back (§6.3), so it is not an applied page.
        return result.IsSuccess;
    }
}

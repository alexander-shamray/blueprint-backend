using System.Diagnostics;
using Common.Infrastructure.Switching;
using Common.Infrastructure.Tracing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ordering.Infrastructure.Pricing;

/// <summary>Commits the reservation of an order that was confirmed, and releases that of one that was cancelled or
/// never placed (ADR-352).</summary>
/// <remarks>Each call is outside any transaction (§6.3) and is repeated after a crash, the order's id being its key.
/// </remarks>
internal sealed class ReservationWorker(
    IServiceScopeFactory scopes,
    ReservationClaims claims,
    PricingMetrics metrics,
    TimeProvider clock,
    ReservationSignal wake,
    ILogger<ReservationWorker> log,
    OperatorSwitches? switches = null) : SwitchedPollingWorker(switches)
{
    /// <summary>The name ADR-113's switches would read; ADR-104 gives Ordering none, so here nothing does.</summary>
    public const string Name = "pricing-reservations";

    private static readonly Action<ILogger, ReservationCall, Guid, Exception?> CallFailed =
        LoggerMessage.Define<ReservationCall, Guid>(
            LogLevel.Warning,
            new EventId(1, nameof(CallFailed)),
            "The {Call} of the pricing reservation for order {OrderId} failed; it backs off.");

    private static readonly Action<ILogger, ReservationCall, Guid, TimeSpan, Exception?> GaveUp =
        LoggerMessage.Define<ReservationCall, Guid, TimeSpan>(
            LogLevel.Error,
            new EventId(2, nameof(GaveUp)),
            "The pricing service did not take the {Call} of the reservation for order {OrderId} within {GiveUpAge}; " +
            "it is not asked again, and a person has to settle it.");

    private static readonly Action<ILogger, Exception?> PassFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(3, nameof(PassFailed)),
            "Settling pricing reservations failed; retrying next pass.");

    private bool _filled;

    private bool _stalled;

    public override string SwitchName => Name;

    protected override TimeSpan PassInterval => TimeSpan.FromSeconds(5);

    protected override IPassWake Wake => wake;

    protected override bool PassFilled => _filled;

    // A service that is down is asked at the tick's pace, however many orders fail meanwhile (ADR-228).
    protected override bool PassStalled => _stalled;

    protected override TimeProvider TimerClock => clock;

    protected override Task RunPassAsync(CancellationToken stoppingToken) => RunOnceAsync(stoppingToken);

    protected override void OnPassFailed(Exception exception) => PassFailed(log, exception);

    /// <summary>One pass, which tests drive rather than race a timer (§12.4).</summary>
    internal async Task<int> RunOnceAsync(CancellationToken ct)
    {
        _filled = _stalled = false;
        await claims.CloseAsync(ct);

        IReadOnlyList<ReservationWork> claimed = await claims.ClaimAsync(ct);
        int settled = 0;
        foreach (ReservationWork work in claimed)
        {
            if (await SettleAsync(work, ct))
                settled++;
        }

        _filled = claimed.Count == ReservationClaims.BatchSize && settled > 0;
        _stalled = claimed.Count > 0 && settled == 0;

        return settled;
    }

    private async Task<bool> SettleAsync(ReservationWork work, CancellationToken ct)
    {
        // A child of the placement that opened the reservation, so the call that ends it joins that trace (§9.4).
        using Activity? span = new StagedTrace(work.TraceParent, work.TraceState).StartClaimed("reservation settle");
        span?.SetTag("ordering.order.id", work.OrderId);

        if (clock.GetUtcNow() - work.OwedSince >= ExternalPricingHop.GiveUpAge)
        {
            if (await claims.GiveUpAsync(work, ct))
            {
                metrics.GaveUp(work.Call);
                GaveUp(log, work.Call, work.OrderId, ExternalPricingHop.GiveUpAge, null);
            }

            return false;
        }

        try
        {
            // A scope a call, so no typed client is kept past its handler's rotation.
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<IReservationSettler>()
                .SettleAsync(work.OrderId, work.Call, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            span?.SetStatus(ActivityStatusCode.Error);
            CallFailed(log, work.Call, work.OrderId, e);
            await claims.FailAsync(work, ct);
            return false;
        }

        await claims.SettledAsync(work, ct);
        return true;
    }
}

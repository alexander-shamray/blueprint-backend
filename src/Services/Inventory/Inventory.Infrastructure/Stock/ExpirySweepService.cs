using Common.Application;
using Common.Infrastructure.Switching;
using Inventory.Application.Stock.SweepExpired;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Inventory.Infrastructure.Stock;

/// <summary>
/// Moves the levels a clock moves: each pass republishes the level of each product a batch of which, at an enabled
/// location, has passed its sellable-until instant, the ledger's application lock letting one replica's pass run at a
/// time (ADR-325).
/// </summary>
public sealed class ExpirySweepService(
    IServiceScopeFactory scopes,
    ILogger<ExpirySweepService> log,
    OperatorSwitches? switches = null)
    : SwitchedPollingWorker(switches)
{
    /// <summary>The name ADR-113's switches would read; Inventory registers none, so here nothing does.</summary>
    public const string Name = "expiry-sweep";

    /// <summary>A constant, not an option, since no environment would set it otherwise (§15.4, ADR-325).</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    // Compiled once, for CA1848 (ADR-019).
    private static readonly Action<ILogger, Exception?> PassFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(1, nameof(PassFailed)),
            "The expiry sweep failed; retrying next pass.");

    private static readonly Action<ILogger, string, Exception?> Refused =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(2, nameof(Refused)),
            "The expiry sweep was refused: {ErrorCode}.");

    private bool _filled;

    public override string SwitchName => Name;

    protected override TimeSpan PassInterval => Interval;

    // A pass at start, so a host restarted more often than the interval still sweeps.
    protected override bool PassAtStart => true;

    // A pass that stopped at its bound left batches behind, so the next starts at once.
    protected override bool PassFilled => _filled;

    protected override async Task RunPassAsync(CancellationToken stoppingToken) =>
        _filled = await RunOnceAsync(stoppingToken);

    protected override void OnPassFailed(Exception exception) => PassFailed(log, exception);

    /// <summary>One pass, public so the suite drives it rather than race a timer.</summary>
    /// <returns>Whether the pass stopped at its bound.</returns>
    public async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        Result<bool> result = await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(new SweepExpiredStockCommand(), ct);

        if (result.IsFailure)
        {
            Refused(log, result.Error.Code, null);
            return false;
        }

        return result.Value;
    }
}

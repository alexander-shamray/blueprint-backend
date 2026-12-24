using Microsoft.Extensions.Hosting;

namespace Common.Infrastructure.Switching;

/// <summary>The loop every <see cref="ISwitchedWorker"/> shares: tick, skip while off, run a pass (ADR-113).</summary>
/// <remarks>
/// A worker supplies its interval, its pass and what a failed pass logs; it does not write the loop, so a change to
/// what a switched-off tick or a failed pass does is made here once (ADR-131).
/// </remarks>
public abstract class SwitchedPollingWorker(OperatorSwitches? switches) : BackgroundService, ISwitchedWorker
{
    /// <inheritdoc />
    public abstract string SwitchName { get; }

    /// <summary>The timer's period: passes start on its ticks, unless the one before filled.</summary>
    protected abstract TimeSpan PassInterval { get; }

    /// <summary>Whether a pass runs before the first tick, so a host restarted often still passes.</summary>
    protected virtual bool PassAtStart => false;

    /// <summary>Whether the next pass starts at once rather than at the next tick, as when the pass just run left
    /// work it can make progress on; the switch is still read before it.</summary>
    protected virtual bool PassFilled => false;

    /// <summary>A request for a pass before the next tick, read with the tick, whichever comes first; null waits
    /// for the tick alone (ADR-228).</summary>
    protected virtual IPassWake? Wake => null;

    /// <summary>Whether <see cref="Wake"/> stays closed until the next tick, as it does after a pass that threw:
    /// a pass that found work and moved none of it, which keeps ADR-163's backoff (ADR-228), or one that has spent
    /// its tick's claim (ADR-233).</summary>
    protected virtual bool PassStalled => false;

    /// <summary>The clock the timer ticks on, so a suite can hold the tick back and see what else starts a
    /// pass.</summary>
    protected virtual TimeProvider TimerClock => TimeProvider.System;

    /// <summary>How long a pass under way at a stop runs before <see cref="Drain"/> fires; null cancels it at
    /// once.</summary>
    protected virtual TimeSpan? StopDrain => null;

    /// <summary>The token a pass gives its rows: the stop's own, or one that fires <see cref="StopDrain"/> after
    /// it.</summary>
    protected CancellationToken Drain { get; private set; }

    /// <summary>One pass. A stop seen at a tick starts none, so a pass under way is the only one it meets.</summary>
    protected abstract Task RunPassAsync(CancellationToken stoppingToken);

    /// <summary>Logs a pass that threw while the host was running; the loop swallows it and ticks again.</summary>
    protected abstract void OnPassFailed(Exception exception);

    // stoppingToken, not ct: CA1725 keeps the base's name, an error under ADR-019.
    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(PassInterval, TimerClock);
        using CancellationTokenSource drain = new();
        using CancellationTokenRegistration stopping = stoppingToken.Register(() =>
        {
            if (StopDrain is TimeSpan budget)
                drain.CancelAfter(budget);
        });

        Drain = StopDrain is null ? stoppingToken : drain.Token;

        bool now = PassAtStart;
        bool wakeOpen = true;
        Task<bool>? tick = null;

        // The token at the head, as a stop can land after a filled pass or a wake asked for the next.
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!now)
            {
                // Kept when a wake overtakes it, as the timer allows one wait at a time.
                tick ??= TickAsync(timer, stoppingToken);

                if (wakeOpen && Wake is { } wake)
                    await Task.WhenAny(tick, wake.Raised);
                else
                    await tick;

                if (tick.IsCompleted)
                {
                    if (!await tick)
                        break;

                    tick = null;
                    wakeOpen = true;
                }

                if (stoppingToken.IsCancellationRequested)
                    break;
            }

            now = false;

            // Before the switch is read: a request left standing by a skipped pass would start the next at once.
            Wake?.Take();

            if (switches?.IsOff(SwitchName) == true)
                continue;

            try
            {
                await RunPassAsync(stoppingToken);
                now = PassFilled && !stoppingToken.IsCancellationRequested;
                wakeOpen = !PassStalled;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // The token, not the type: a call's own deadline throws the same type, and an escape stops the host.
                OnPassFailed(ex);
                wakeOpen = false;
            }
        }
    }

    private static async Task<bool> TickAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return !stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }
}

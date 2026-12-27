using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Common.Infrastructure.Switching;

/// <summary>Stops a receive endpoint while its name is switched off, and starts it again when not (ADR-113).</summary>
/// <remarks>
/// Stopping leaves the messages in the queue, and the inbox absorbs any redelivery (§9.5). The bus check reads
/// a stopped endpoint Degraded, and one off since configuration not at all, so operator-switches reports it (ADR-144).
/// </remarks>
public sealed class ReceiveEndpointSwitch : IReceiveEndpointObserver, IDisposable
{
    private static readonly Action<ILogger, string, Exception?> Stopped =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(1, nameof(Stopped)),
            "Receive endpoint {Queue} stopped by an operator switch; its messages wait in the queue.");

    private static readonly Action<ILogger, string, Exception?> Started =
        LoggerMessage.Define<string>(
            LogLevel.Information,
            new EventId(2, nameof(Started)),
            "Receive endpoint {Queue} started again; its name is no longer switched off.");

    private static readonly Action<ILogger, string, TimeSpan, Exception?> ApplyFailed =
        LoggerMessage.Define<string, TimeSpan>(
            LogLevel.Error,
            new EventId(3, nameof(ApplyFailed)),
            "The operator switch could not change receive endpoint {Queue}; it retries in {Delay}.");

    private static readonly Action<ILogger, string, Exception?> Undeclared =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(4, nameof(Undeclared)),
            "The operator switch names {Name}, which no receive endpoint or worker declares; nothing is switched.");

    private static readonly Action<ILogger, string, Exception?> Changed =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(5, nameof(Changed)),
            "The operator switches now off: [{Names}]. A loop named here skips its pass on each tick.");

    private static readonly Action<ILogger, Exception?> ReportFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(6, nameof(ReportFailed)),
            "The operator switch could not log the names now off.");

    private static readonly Action<ILogger, string, Exception?> Connected =
        LoggerMessage.Define<string>(
            LogLevel.Information,
            new EventId(7, nameof(Connected)),
            "Receive endpoint {Queue} connected; it was switched off when the bus was configured.");

    private static readonly Action<ILogger, string, Exception?> TopologyDeclared =
        LoggerMessage.Define<string>(
            LogLevel.Information,
            new EventId(8, nameof(TopologyDeclared)),
            "Receive endpoint {Queue} is switched off; its queue and bindings are declared, and nothing consumes it.");

    private static readonly Action<ILogger, string, Exception?> TopologyBusAbandoned =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(9, nameof(TopologyBusAbandoned)),
            "The bus that declared receive endpoint {Queue} did not stop; its broker connection may stay open.");

    private readonly OperatorSwitches _switches;
    private readonly ILogger<ReceiveEndpointSwitch> _log;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _disposed = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, IReceiveEndpoint> _endpoints = new(StringComparer.Ordinal);
    private readonly HashSet<string> _stopped = new(StringComparer.Ordinal);
    private readonly HashSet<string> _retrying = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unsettled = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<IReceiveEndpointConfigurator>> _switchable = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deferred = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unregistered = new(StringComparer.Ordinal);
    private readonly HashSet<string> _topologyPending = new(StringComparer.Ordinal);
    private readonly HashSet<string> _declaring = new(StringComparer.Ordinal);
    private readonly IDisposable? _subscription;
    private IServiceProvider? _services;
    private Func<Action<IBusFactoryConfigurator>, IBusControl>? _topologyBus;

    /// <summary>The wait before a failed stop or start is tried again, doubling up to
    /// <see cref="LastRetry"/>.</summary>
    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan LastRetry = TimeSpan.FromMinutes(1);

    /// <summary>How long one declaration of a deferred endpoint's topology may take before it is cancelled; one that
    /// ignores that is abandoned at twice this, and either is retried.</summary>
    public static readonly TimeSpan TopologyTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long each of the two stops a topology bus is given may take.</summary>
    public static readonly TimeSpan TopologyStopTimeout = TimeSpan.FromSeconds(5);

    // The logger is optional, since a suite builds a bus without logging and the switch is not the reason to add it.
    public ReceiveEndpointSwitch(
        OperatorSwitches switches,
        ILogger<ReceiveEndpointSwitch>? log = null,
        TimeProvider? clock = null)
    {
        _switches = switches;
        _log = log ?? NullLogger<ReceiveEndpointSwitch>.Instance;
        _clock = clock ?? TimeProvider.System;
        _subscription = switches.OnChange(() => _ = ApplyAllAsync());
    }

    public bool IsStopped(string queue)
    {
        lock (_endpoints)
            return _stopped.Contains(queue);
    }

    /// <summary>The endpoints the bus configured without <c>SwitchedReceiveEndpoint</c>.</summary>
    public IReadOnlyCollection<string> Unregistered
    {
        get
        {
            lock (_endpoints)
                return [.. _unregistered.Order(StringComparer.Ordinal)];
        }
    }

    /// <summary>The deferred endpoints whose queue and bindings are not yet declared; a failed declaration stays here
    /// until a retry lands.</summary>
    public IReadOnlyCollection<string> TopologyPending
    {
        get
        {
            lock (_endpoints)
                return [.. _topologyPending.Order(StringComparer.Ordinal)];
        }
    }

    /// <summary>
    /// The container the bus was configured from, holding the connector a deferred endpoint needs, and the factory
    /// for a bus configured as the host's is, which declares a deferred endpoint's topology (ADR-145).
    /// </summary>
    public void Attach(IServiceProvider services, Func<Action<IBusFactoryConfigurator>, IBusControl> topologyBus)
    {
        _services = services;
        _topologyBus = topologyBus;
    }

    /// <summary>Starts declaring the topology of every endpoint deferred so far, as the bus starts; each declaration
    /// retries on its own (ADR-145).</summary>
    public async Task DeclareDeferredAsync()
    {
        string[] queues;
        lock (_endpoints)
            queues = [.. _deferred];

        foreach (string queue in queues)
            await ApplyAsync(queue);
    }

    /// <summary>
    /// Records how a switchable endpoint is configured and whether the bus should configure it now: false when its
    /// switch is off, so the bus never consumes from it until the switch connects it (ADR-144).
    /// </summary>
    public bool Register(string queue, Action<IReceiveEndpointConfigurator> configure)
    {
        // Unattached means ConnectOperatorSwitch has not run, so Configured would never see one configured now.
        if (_services is null)
        {
            throw new InvalidOperationException(
                $"Receive endpoint {queue} is registered before ConnectOperatorSwitch.");
        }

        // Read under the lock, so a reload that turns the name on either sees it deferred or finds it configured.
        bool off;
        lock (_endpoints)
        {
            if (!_switchable.TryAdd(queue, configure))
                throw new InvalidOperationException($"Receive endpoint {queue} is registered with the switch twice.");

            // Declared before the lock is released, so a sweep that finds it deferred never finds it undeclared; one
            // configured now is declared by Configured, as the bus configures it.
            off = _switches.IsOff(queue);
            if (off)
            {
                _switches.DeclareEndpoint(queue);
                _deferred.Add(queue);
                _stopped.Add(queue);
                _topologyPending.Add(queue);
            }
        }

        return !off;
    }

    /// <summary>Called as the bus configures each endpoint, so a host test sees them without a broker.</summary>
    public void Configured(IReceiveEndpointConfigurator configurator)
    {
        // The bus's own reply endpoint is temporary and named per instance; stopping it breaks the bus, not a duty.
        if (configurator.InputAddress.Query.Contains("temporary=true", StringComparison.Ordinal))
            return;

        // An endpoint the switch did not register starts before a switch that is off can stop it, so the host tests
        // read this list (ADR-144); it is still stopped from Ready, as every endpoint was before.
        string queue = QueueOf(configurator.InputAddress);
        lock (_endpoints)
        {
            if (!_switchable.ContainsKey(queue))
                _unregistered.Add(queue);
        }

        _switches.DeclareEndpoint(queue);
        configurator.ConnectReceiveEndpointObserver(this);
    }

    public Task Ready(ReceiveEndpointReady ready)
    {
        string queue = QueueOf(ready.InputAddress);
        lock (_endpoints)
            _endpoints[queue] = ready.ReceiveEndpoint;

        // Off by now: thrown before this endpoint was ready, or configured without the helper, so what the broker
        // delivered before the stop lands still runs (ADR-144). Off the callback, since the bus waits on it and a stop
        // waits on the bus.
        if (_switches.IsOff(queue))
            _ = Task.Run(() => ApplyAsync(queue));

        return Task.CompletedTask;
    }

    public Task Stopping(ReceiveEndpointStopping stopping) => Task.CompletedTask;

    public Task Completed(ReceiveEndpointCompleted completed) => Task.CompletedTask;

    public Task Faulted(ReceiveEndpointFaulted faulted) => Task.CompletedTask;

    public void Dispose()
    {
        // The gate is left undisposed: it holds no wait handle, and a callback still in flight at shutdown would
        // otherwise fault on a released semaphore. The token source likewise, since a retry may still be waiting on it.
        _subscription?.Dispose();
        _disposed.Cancel();
    }

    /// <summary>Brings every known endpoint to the state the configuration now asks for.</summary>
    public async Task ApplyAllAsync()
    {
        string[] queues;
        lock (_endpoints)
            queues = [.. _endpoints.Keys.Union(_deferred, StringComparer.Ordinal)];

        foreach (string queue in queues)
            await ApplyAsync(queue);

        // Fire-and-forget from the change callback, so nothing here may fault unobserved.
        try
        {
            Changed(_log, string.Join(", ", _switches.Off), null);

            foreach (string name in _switches.Undeclared)
                Undeclared(_log, name, null);
        }
        catch (Exception ex)
        {
            ReportFailed(_log, ex);
        }
    }

    private async Task ApplyAsync(string queue, int attempt = 0)
    {
        TimeSpan? retry = null;
        bool claimed = false;
        Action<IReceiveEndpointConfigurator>? declare = null;

        await _gate.WaitAsync();
        try
        {
            IReceiveEndpoint? endpoint;
            bool stopped;
            bool unsettled;
            Action<IReceiveEndpointConfigurator>? deferred;
            bool pending;
            lock (_endpoints)
            {
                _endpoints.TryGetValue(queue, out endpoint);
                stopped = _stopped.Contains(queue);
                unsettled = _unsettled.Contains(queue);
                deferred = _deferred.Contains(queue) ? _switchable[queue] : null;
                pending = _topologyPending.Contains(queue);
            }

            // Never configured, since its switch was off when the bus was: its topology declared while it stays off,
            // connected once it is on, and stopped and started like any other endpoint from then on.
            bool off = _switches.IsOff(queue);
            if (deferred is not null)
            {
                if (!off)
                {
                    await ConnectAsync(queue, deferred);
                }
                else if (pending)
                {
                    lock (_endpoints)
                        declare = _declaring.Add(queue) ? deferred : null;
                }
            }

            // Unsettled is a start whose undoing stop failed, so the endpoint may be running whatever the set says;
            // it is stopped first either way, and stays unsettled until a stop succeeds.
            else if (endpoint is not null && off && (!stopped || unsettled))
            {
                await endpoint.Stop();
                lock (_endpoints)
                {
                    _stopped.Add(queue);
                    _unsettled.Remove(queue);
                }

                Stopped(_log, queue, null);
            }
            else if (endpoint is not null && !off && stopped)
            {
                if (unsettled)
                {
                    await endpoint.Stop();
                    lock (_endpoints)
                        _unsettled.Remove(queue);
                }

                await ReadyOrStoppedAsync(queue, endpoint, endpoint.Start().Ready);

                lock (_endpoints)
                    _stopped.Remove(queue);
                Started(_log, queue, null);
            }
        }
        catch (Exception ex)
        {
            // Retried on its own, since nothing else may come: a stop that failed leaves the queue consuming. The claim
            // is taken under the gate, so a failure behind this one finds it and a late arming cannot add a chain, and
            // last, so a log call that throws cannot leave a claim with no timer behind it.
            retry = Backoff(attempt);
            ApplyFailed(_log, queue, retry.Value, ex);
            claimed = ClaimRetry(queue);
        }
        finally
        {
            _gate.Release();
        }

        // Outside the gate and not awaited: a broker that stalls new connections would otherwise hold every stop, and
        // every later queue of the same sweep, behind it. It retries on its own.
        if (declare is not null)
            _ = DeclareTopologyAsync(queue, declare, attempt);

        if (claimed && retry is TimeSpan delay)
            _ = RetryAsync(queue, delay, attempt + 1);
    }

    // One pending retry per queue: a reload during a long broker fault would otherwise add a chain each time.
    private void ScheduleRetry(string queue, TimeSpan delay, int attempt)
    {
        if (ClaimRetry(queue))
            _ = RetryAsync(queue, delay, attempt + 1);
    }

    private bool ClaimRetry(string queue)
    {
        lock (_endpoints)
            return _retrying.Add(queue);
    }

    // Called under the gate. The endpoint is kept the moment it exists, still counted stopped, so one whose Ready
    // faults is retried by the start above and never connected twice; a later switch stops and starts it likewise.
    private async Task ConnectAsync(string queue, Action<IReceiveEndpointConfigurator> configure)
    {
        IServiceProvider services = _services ??
            throw new InvalidOperationException("The switch was never attached to the bus's container.");

        HostReceiveEndpointHandle handle = services
            .GetRequiredService<IReceiveEndpointConnector>()
            .ConnectReceiveEndpoint(queue, (_, e) => configure(e));
        lock (_endpoints)
        {
            _endpoints[queue] = handle.ReceiveEndpoint;
            _deferred.Remove(queue);
            _topologyPending.Remove(queue);
        }

        await ReadyOrStoppedAsync(queue, handle.ReceiveEndpoint, handle.Ready);

        lock (_endpoints)
            _stopped.Remove(queue);
        Connected(_log, queue, null);
    }

    // Not under the gate, and once per queue at a time. A bus deploying topology only declares the queue, its exchanges
    // and its bindings and never consumes, so what is routed to the queue while it is off waits there (ADR-145).
    private async Task DeclareTopologyAsync(string queue, Action<IReceiveEndpointConfigurator> configure, int attempt)
    {
        TimeSpan? retry = null;
        IBusControl? started = null;
        try
        {
            Func<Action<IBusFactoryConfigurator>, IBusControl> topologyBus = _topologyBus ??
                throw new InvalidOperationException("The switch was never attached to the bus's container.");

            IBusControl bus = topologyBus(cfg =>
            {
                cfg.DeployTopologyOnly = true;
                cfg.ReceiveEndpoint(queue, configure);
            });

            // Bounded twice, since a start waits for the broker for as long as its token allows, and a cancelled one
            // stops its bus with no limit of its own; the later bound leaves the broker's reason to be logged.
            using CancellationTokenSource timeout = new(TopologyTimeout, _clock);
            using CancellationTokenSource bounded =
                CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, _disposed.Token);
            await bus.StartAsync(bounded.Token).WaitAsync(TopologyTimeout * 2, _clock, _disposed.Token);
            started = bus;

            // A switch turned on meanwhile has connected it, and then the log line below would be false.
            bool deferred;
            lock (_endpoints)
            {
                _topologyPending.Remove(queue);
                deferred = _deferred.Contains(queue);
            }

            if (deferred)
                TopologyDeclared(_log, queue, null);
        }
        catch (Exception ex)
        {
            retry = Backoff(attempt);
            ApplyFailed(_log, queue, retry.Value, ex);
        }
        finally
        {
            lock (_endpoints)
                _declaring.Remove(queue);
        }

        if (retry is TimeSpan delay)
            ScheduleRetry(queue, delay, attempt);

        // After the declaration is counted, since a started bus has declared everything and its stop can hang.
        if (started is not null)
            await StopTopologyBusAsync(queue, started);
    }

    // MassTransit's stop never returns, whatever its token says, when it overtakes the endpoint's ready signal. Asking
    // again ends the first stop too and closes the connection, so one that hangs is asked once more.
    private async Task StopTopologyBusAsync(string queue, IBusControl bus)
    {
        try
        {
            try
            {
                await bus.StopAsync(CancellationToken.None).WaitAsync(TopologyStopTimeout, _clock, _disposed.Token);
            }
            catch (TimeoutException)
            {
                await bus.StopAsync(CancellationToken.None).WaitAsync(TopologyStopTimeout, _clock, _disposed.Token);
            }
        }
        catch (OperationCanceledException) when (_disposed.IsCancellationRequested)
        {
            // The host is going down, and its process takes the connection with it.
        }
        catch (Exception ex)
        {
            TopologyBusAbandoned(_log, queue, ex);
        }
    }

    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromTicks(Math.Min(FirstRetry.Ticks << Math.Min(attempt, 16), LastRetry.Ticks));

    // Stopped again when Ready faults, so the retry starts a stopped endpoint and not one that is already started.
    private async Task ReadyOrStoppedAsync(string queue, IReceiveEndpoint endpoint, Task ready)
    {
        try
        {
            await ready;
        }
        catch (Exception readyFault)
        {
            try
            {
                await endpoint.Stop();
            }
            catch (Exception stopFault)
            {
                lock (_endpoints)
                    _unsettled.Add(queue);
                throw new AggregateException(readyFault, stopFault);
            }

            throw;
        }
    }

    private async Task RetryAsync(string queue, TimeSpan delay, int attempt)
    {
        try
        {
            await Task.Delay(delay, _clock, _disposed.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (_endpoints)
            _retrying.Remove(queue);

        // Asks the switch again, so a retry after the operator changed their mind converges on the new state.
        await ApplyAsync(queue, attempt);
    }

    private static string QueueOf(Uri address) =>
        address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)[^1];
}

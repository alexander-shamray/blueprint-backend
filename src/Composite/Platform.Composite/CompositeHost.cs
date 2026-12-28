using Common.Web;
using Grpc.Net.ClientFactory;
using MassTransit;
using MassTransit.Logging;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;

namespace Platform.Composite;

/// <summary>The hosts ADR-226 runs in one process, each built by its own <c>Build</c>.</summary>
/// <remarks>A host reads its own <c>appsettings.json</c>, then the process's configuration, then the subtree
/// <c>Hosts:{name}</c> of this host's, so a key two hosts value differently, a broker account (ADR-036) or an
/// endpoint, is set for one under its name while a key under no name serves all.</remarks>
public sealed class CompositeHost : IAsyncDisposable
{
    /// <summary>The section a host's own subtree hangs from, by its name in <see cref="HostTable"/>.</summary>
    public const string HostsSection = "Hosts";

    /// <summary>The hosts to run, by name; absent or empty runs every row of <see cref="HostTable"/>.</summary>
    public const string RunSection = "Composite:Run";

    // A hop's address is a literal in the host that makes it (§9.7), so its subtree names the client and this
    // host sets the address as that host's own suite does, after the host's registration. It is where a call
    // goes that ADR-227 does not answer in process.
    private const string GrpcClientsSection = "GrpcClients";

    private static readonly TimeSpan ReadyPoll = TimeSpan.FromSeconds(1);

    private readonly IConfiguration _configuration;
    private readonly List<KeyValuePair<string, WebApplication>> _hosts;

    private CompositeHost(
        IConfiguration configuration,
        List<KeyValuePair<string, WebApplication>> hosts,
        InProcessGrpc grpc,
        ProcessTelemetry telemetry)
    {
        _configuration = configuration;
        _hosts = hosts;
        Hosts = hosts.ToDictionary(h => h.Key, h => h.Value, StringComparer.Ordinal);
        Grpc = grpc;
        Telemetry = telemetry;
    }

    /// <summary>The built hosts by name, each with the container its own <c>Build</c> gave it.</summary>
    public IReadOnlyDictionary<string, WebApplication> Hosts { get; }

    /// <summary>ADR-227's answer in process to a hop between two of <see cref="Hosts"/>.</summary>
    public InProcessGrpc Grpc { get; }

    /// <summary>ADR-230's providers for what no one of <see cref="Hosts"/> can own.</summary>
    public ProcessTelemetry Telemetry { get; }

    /// <summary>The file this host's defaults ship in, beside the assembly.</summary>
    /// <remarks>Not <c>appsettings.json</c>: every host ADR-226 has this one reference copies its own to the one
    /// output root under that name, and which of them lands there is the build's choice.</remarks>
    public const string DefaultsFile = "composite.json";

    /// <summary>This host's own configuration: its defaults, the environment, the arguments.</summary>
    public static IConfigurationRoot Configuration(string[] args) =>
        new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile(DefaultsFile, optional: false)
            .AddEnvironmentVariables()
            .AddCommandLine(args)
            .Build();

    /// <summary>The names <paramref name="configuration"/> asks for, in <see cref="HostTable"/>'s order.</summary>
    public static IReadOnlyList<string> Named(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        IConfigurationSection run = configuration.GetSection(RunSection);

        if (!string.IsNullOrEmpty(run.Value))
        {
            throw new InvalidOperationException(
                $"'{RunSection}' is one value and not a list, which binds to no entry and would run every host. " +
                "Give each name an index of its own, from Composite__Run__0 (ADR-226).");
        }

        string[] asked = run.Get<string[]>() ?? [];
        string[] known = [.. HostTable.All.Select(row => row.Key)];
        string[] unknown = [.. asked.Except(known, StringComparer.Ordinal)];

        if (unknown.Length > 0)
        {
            throw new InvalidOperationException(
                $"'{RunSection}' names {string.Join(", ", unknown)}, which HostTable does not hold. Its rows are " +
                $"{string.Join(", ", known)} (ADR-226).");
        }

        return asked.Length == 0 ? known : [.. known.Where(asked.Contains)];
    }

    /// <summary>What decides one host's endpoints: its own file, then its subtree of this host's.</summary>
    public static IConfiguration EndpointsOf(IConfiguration configuration, string host)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return new ConfigurationBuilder()
            .SetBasePath(ContentRoot(host))
            .AddJsonFile("appsettings.json", optional: true)
            .AddConfiguration(configuration.GetSection($"{HostsSection}:{host}"))
            .Build();
    }

    /// <summary>Builds every named host, none started.</summary>
    /// <param name="configuration">This host's configuration, whose <c>Hosts</c> subtrees the hosts read.</param>
    /// <param name="args">The process's arguments, which every host reads as its own entry point would.</param>
    /// <param name="services">Registrations made in one host's container after its own, by its name.</param>
    /// <param name="telemetry">Registrations made in <see cref="Telemetry"/>'s container after its own.</param>
    public static CompositeHost Build(
        IConfiguration configuration,
        string[] args,
        Action<string, IServiceCollection>? services = null,
        Action<IServiceCollection>? telemetry = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        List<KeyValuePair<string, WebApplication>> built = [];
        InProcessGrpc grpc = new(configuration);
        TextMapPropagator sdk = HostPropagator.SdkDefault();
        TextMapPropagator entered = Propagators.DefaultTextMapPropagator;
        ILogContext? logged = LogContext.Current;
        try
        {
            foreach (string name in Named(configuration))
            {
                // What a process of its own starts a host's Build with, whichever host was built before it.
                Sdk.SetDefaultTextMapPropagator(sdk);

                // MassTransit's log context is ambient and a bus takes one only where none is, so the first
                // host's would log every later host's bus, and each of their consumers' retries, as its own.
                LogContext.Current = null;

                // The image's ASPNETCORE_HTTP_PORTS is one value for the process, so a host with no endpoint of
                // its own would take the port its neighbour took.
                if (HealthProbe.PortOf(EndpointsOf(configuration, name)) is null)
                {
                    throw new InvalidOperationException(
                        $"Host '{name}' has no HTTP/1.1 endpoint under '{HostsSection}:{name}:Kestrel:Endpoints'. " +
                        "Every host the composite host runs listens on a port of its own (ADR-226).");
                }

                IConfigurationSection own = configuration.GetSection($"{HostsSection}:{name}");
                HostPlacement placement = new()
                {
                    ContentRoot = ContentRoot(name),
                    Configuration = sources => sources.AddConfiguration(own),
                    Services = registrations =>
                    {
                        // A signal stops the process once, through RunAsync, and not each host through a
                        // listener of its own, which would read as every host failing.
                        registrations.AddSingleton<IHostLifetime, ProcessOwnedLifetime>();

                        foreach (IConfigurationSection client in own.GetSection(GrpcClientsSection).GetChildren())
                        {
                            Uri address = new(
                                client["Address"] ?? throw new InvalidOperationException(
                                    $"'{client.Path}' names a client and no Address (ADR-226)."),
                                UriKind.Absolute);

                            registrations.Configure<GrpcClientFactoryOptions>(client.Key, o => o.Address = address);
                        }

                        // ADR-230: what the process owns leaves the host, and the default propagator its
                        // Build has just left stays with it.
                        ProcessTelemetry.Join(registrations);
                        SpanHost.Join(registrations);
                        registrations.AddSingleton(new HostPropagator.Choice(Propagators.DefaultTextMapPropagator));

                        grpc.Join(name, registrations);
                        services?.Invoke(name, registrations);
                    }
                };

                HostBuild build = HostTable.All.Single(row => row.Key == name).Value;
                built.Add(new(name, build(args, placement)));
            }

            // The last host's is not the caller's, on whose flow every host is then started.
            LogContext.Current = logged;

            grpc.Map(built);

            ProcessTelemetry process = ProcessTelemetry.Build(configuration, built, telemetry);

            // Last, once every host's own choice is in its container for this one to answer by.
            Sdk.SetDefaultTextMapPropagator(new HostPropagator(sdk));

            return new CompositeHost(configuration, built, grpc, process);
        }
        catch
        {
            foreach (KeyValuePair<string, WebApplication> host in built)
                ((IDisposable)host.Value).Dispose();

            grpc.Dispose();
            Sdk.SetDefaultTextMapPropagator(entered);
            LogContext.Current = logged;

            throw;
        }
    }

    /// <summary>Starts the hosts in order and runs them until one stops or <paramref name="shutdown"/> asks:
    /// 0 for a stop that was asked for, 1 for a host that stopped by itself.</summary>
    /// <remarks>One host's stop is the process's, as <c>AddCommonWebDefaults</c>' <c>StopHost</c> is one
    /// host's (ADR-226); whatever restarts a container restarts them all.</remarks>
    public async Task<int> RunAsync(CancellationToken shutdown)
    {
        TaskCompletionSource<string> stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<CancellationTokenRegistration> listeners = [];
        List<WebApplication> started = [];

        foreach ((string name, WebApplication host) in _hosts)
            listeners.Add(host.Lifetime.ApplicationStopping.Register(() => stopped.TrySetResult(name)));

        try
        {
            foreach ((string name, WebApplication host) in _hosts)
            {
                if (stopped.Task.IsCompleted)
                    break;

                started.Add(host);
                await SpanHost.WithinAsync(host, () => host.StartAsync(shutdown));

                // Ready before the next starts, which is what a unit's `depends_on` gives the default form.
                IConfiguration endpoints = EndpointsOf(_configuration, name);
                while (!stopped.Task.IsCompleted && await HealthProbe.RunAsync(endpoints) != 0)
                    await Task.Delay(ReadyPoll, shutdown);
            }

            string first = await stopped.Task.WaitAsync(shutdown);
            await Console.Error.WriteLineAsync(
                $"Host '{first}' stopped, so the composite host stops every other with it (ADR-226).");

            return 1;
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            return 0;
        }
        finally
        {
            foreach (CancellationTokenRegistration listener in listeners)
                await listener.DisposeAsync();

            // Together, since a container's stop grace is one budget and not one a host (§15.3).
            await Task.WhenAll(
                started.Select(host => SpanHost.WithinAsync(host, () => host.StopAsync(CancellationToken.None))));
        }
    }

    /// <summary>§14.1's healthcheck for the process: 0 only when every named host's readiness answers 200.</summary>
    public static Task<int> ProbeAsync() => ProbeAsync(Configuration([]));

    /// <summary>The same over a configuration the caller holds.</summary>
    public static async Task<int> ProbeAsync(IConfiguration configuration)
    {
        int[] answers = await Task.WhenAll(
            Named(configuration).Select(host => HealthProbe.RunAsync(EndpointsOf(configuration, host))));

        return answers.Any(answer => answer != 0) ? 1 : 0;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (KeyValuePair<string, WebApplication> host in _hosts)
            await host.Value.DisposeAsync();

        Grpc.Dispose();

        // Last, so what a host recorded while it stopped is still exported.
        Telemetry.Dispose();
    }

    // A host that ships no appsettings.json has no directory, and takes the parent, which holds no file either.
    private static string ContentRoot(string host)
    {
        string hosts = Path.Combine(AppContext.BaseDirectory, "hosts");
        string own = Path.Combine(hosts, host);

        return Directory.Exists(own) ? own : hosts;
    }

    /// <summary>A lifetime that listens for nothing, in place of the console's in every host.</summary>
    private sealed class ProcessOwnedLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

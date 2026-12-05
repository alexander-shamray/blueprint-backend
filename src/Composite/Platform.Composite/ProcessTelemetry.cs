using System.Diagnostics.Metrics;
using Common.Web;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry;
using OpenTelemetry.Instrumentation.StackExchangeRedis;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using StackExchange.Redis;

namespace Platform.Composite;

/// <summary>The telemetry no one host can own while they share a process (ADR-230): every span, and the
/// measurements of a meter no host's container made.</summary>
/// <remarks>A source's name and such a meter's are the process's, so a provider a host would hear them once a
/// host. What a host's own <see cref="IMeterFactory"/> made, and what its loggers write, stay that host's, under
/// its own <c>service.name</c>.</remarks>
public sealed class ProcessTelemetry : IDisposable
{
    private readonly ServiceProvider _services;

    private ProcessTelemetry(ServiceProvider services)
    {
        _services = services;
        Meters = services.GetRequiredService<MeterProvider>();
        Traces = services.GetRequiredService<TracerProvider>();
    }

    /// <summary>The provider of the measurements no host's own meter factory scoped.</summary>
    public MeterProvider Meters { get; }

    /// <summary>The process's one tracer provider.</summary>
    public TracerProvider Traces { get; }

    /// <summary>Leaves one host what is its own: no tracer provider, and of the meters only its factory's.</summary>
    /// <remarks>After the host's own registrations, so it removes whichever of them asked for tracing:
    /// <c>AddObservability</c>, <c>AddRedisConnections</c> or one a later host adds (ADR-230).</remarks>
    public static void Join(IServiceCollection registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);

        registrations.RemoveAll<TracerProvider>();

        registrations.ConfigureOpenTelemetryMeterProvider((provider, meters) =>
        {
            IMeterFactory own = provider.GetRequiredService<IMeterFactory>();

            meters.AddView(instrument => Kept(ReferenceEquals(instrument.Meter.Scope, own)));
        });
    }

    /// <summary>Builds the process's providers over what <paramref name="hosts"/> would each have subscribed
    /// to, exporting as <c>AddObservability</c> does and under this host's own name.</summary>
    /// <param name="configuration">This host's configuration, which the SDK reads its own variables from.</param>
    /// <param name="hosts">The built hosts, each joined by <see cref="Join"/>.</param>
    /// <param name="services">Registrations made after this type's own, as a host's placement makes them.</param>
    public static ProcessTelemetry Build(
        IConfiguration configuration,
        IReadOnlyList<KeyValuePair<string, WebApplication>> hosts,
        Action<IServiceCollection>? services = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(hosts);

        string name = ObservabilityExtensions.ServiceName(
            configuration,
            typeof(ProcessTelemetry).Assembly.GetName().Name!);

        // The arguments are the process's, so every host reads the one environment.
        string environment = hosts[0].Value.Environment.EnvironmentName;

        string[] prefixes =
        [
            .. hosts
                .Select(host => ObservabilityExtensions.ServicePrefix(host.Value.Environment.ApplicationName))
                .Distinct(StringComparer.Ordinal)
        ];

        ServiceCollection registrations = new();
        registrations.AddSingleton(configuration);

        // By the host's name, which its connections are handed to the instrumentation under below.
        foreach (KeyValuePair<string, WebApplication> host in hosts)
        {
            registrations.Configure<StackExchangeRedisInstrumentationOptions>(
                host.Key,
                options => SpanHost.Enrich(options, host.Value));
        }

        registrations
            .AddOpenTelemetry()
            .ConfigureResource(resource => resource.DescribeHost(name, environment))
            .WithMetrics(meters =>
            {
                foreach (string prefix in prefixes)
                    meters.SubscribeMeters(prefix);

                // The process's own, which no host's prefix names (ADR-227).
                meters.AddMeter(InProcessGrpc.MeterName);

                meters.AddView(instrument => Kept(instrument.Meter.Scope is null));
            })
            .WithTracing(tracing => tracing
                .AddProcessor(new SpanHost.Stamp())
                .SubscribeSources()
                // AddRedisConnections' block, which no host runs here: it hangs from the provider Join removes.
                .AddRedisInstrumentation()
                .ConfigureRedisInstrumentation((_, redis) =>
                {
                    foreach (KeyValuePair<string, WebApplication> host in hosts)
                    {
                        foreach (IConnectionMultiplexer connection in
                            host.Value.Services.GetKeyedServices<IConnectionMultiplexer>(KeyedService.AnyKey))
                        {
                            redis.AddConnection(host.Key, connection);
                        }
                    }
                }))
            .UseOtlpExporter();

        services?.Invoke(registrations);

        ServiceProvider built = registrations.BuildServiceProvider();
        try
        {
            return new ProcessTelemetry(built);
        }
        catch
        {
            built.Dispose();

            throw;
        }
    }

    public void Dispose() => _services.Dispose();

    // A view that answers null leaves the instrument its default stream.
    private static MetricStreamConfiguration? Kept(bool own) => own ? null : MetricStreamConfiguration.Drop;
}

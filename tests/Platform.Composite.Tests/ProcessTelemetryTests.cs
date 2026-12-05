using System.Collections;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Common.Infrastructure.Outbox;
using Common.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Shouldly;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>ADR-230 held where telemetry is exported: in a composite host of two hosts a span, a measurement
/// and a log line each leave the process once, under the name of the one that owns it.</summary>
[Collection(nameof(CompositeCollection))]
[Trait("Category", "Integration")]
public sealed class ProcessTelemetryTests(CompositeWorld world)
{
    private const string Process = "the process";
    private const string Service = "notifications-api";
    private const string Edge = "gateway";

    // Two hosts that hold no queue, so the world's own are the only consumers.
    private static readonly string[] Pair = [Service, Edge];

    private const string Sent = "0af7651916cd43dd8448eb211c80319c";
    private const string TraceParent = $"00-{Sent}-b7ad6b7169203331-01";

    [Fact]
    public async Task A_span_is_exported_once_whichever_host_it_was_started_in()
    {
        Exported<Activity> spans = [];
        IConfigurationRoot configuration = world.Configuration(Pair);

        Activity shared;
        ActivityTraceId caller;
        TracerProvider?[] own;
        object? name;
        string served = $"/probe-{Guid.NewGuid():N}";
        string edge = $"/probe-{Guid.NewGuid():N}";

        await using (CompositeHost composite = CompositeWorld.Build(
            configuration,
            (_, host) => host.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(spans)),
            process => process.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(spans))))
        {
            using CancellationTokenSource shutdown = new();
            Task<int> run = composite.RunAsync(shutdown.Token);
            await CompositeWorld.ReadyAsync(configuration, run);

            // A source every host's AddObservability names, as a dispatcher in either host has it.
            using (ActivitySource outbox = new(OutboxDispatcher.ActivitySourceName))
            {
                shared = outbox.StartActivity("probe").ShouldNotBeNull();
                shared.Stop();
            }

            // The caller's trace, which the client sends as any instrumented caller of either host does.
            using (Activity calling = new Activity("caller").Start())
            {
                // Sampled, or the SDK's parent-based default drops what follows it.
                calling.ActivityTraceFlags = ActivityTraceFlags.Recorded;
                caller = calling.TraceId;

                await AskAsync(configuration, Service, served);
                await AskAsync(configuration, Edge, edge);
            }

            // Stopped before the count, so no request's span is still to end.
            await shutdown.CancelAsync();
            (await run).ShouldBe(0);

            own = [.. composite.Hosts.Values.Select(host => host.Services.GetService<TracerProvider>())];
            name = Named(composite.Telemetry.Traces.GetResource());
        }

        spans.Snapshot().Count(span => span.SpanId == shared.SpanId).ShouldBe(1);

        // A service joins the trace its caller sent, as it does in a process of its own.
        Served(spans, served).ShouldHaveSingleItem().TraceId.ShouldBe(caller);

        // ADR-083's root trace at the edge, which the caller's context does not choose.
        Activity root = Served(spans, edge).ShouldHaveSingleItem();
        root.TraceId.ShouldNotBe(caller);
        root.ParentSpanId.ShouldBe(default);

        // No host has a provider to hear the process's sources by, and the one that does is the process's.
        own.ShouldAllBe(provider => provider == null);
        name.ShouldBe(typeof(CompositeHost).Assembly.GetName().Name);
    }

    [Fact]
    public async Task A_measurement_is_exported_once_by_the_host_whose_meter_factory_made_its_meter()
    {
        Dictionary<string, Exported<Metric>> metrics = Pair.Append(Process).ToDictionary(
            name => name,
            _ => new Exported<Metric>());

        await using CompositeHost composite = CompositeWorld.Build(
            world.Configuration(Pair),
            (name, host) => host.ConfigureOpenTelemetryMeterProvider(m => m.AddInMemoryExporter(metrics[name])),
            process => process.ConfigureOpenTelemetryMeterProvider(m => m.AddInMemoryExporter(metrics[Process])));

        // Before the measurements, since a provider hears only what is recorded once it listens.
        MeterProvider[] providers =
        [
            .. composite.Hosts.Values.Select(host => host.Services.GetRequiredService<MeterProvider>()),
            composite.Telemetry.Meters
        ];

        // §13.2's shared meter, as each host's own RequestMetrics makes it, one no factory made, as
        // MassTransit's is, and the composite host's own, which no host's prefix names.
        composite.Hosts[Service].Services
            .GetRequiredService<IMeterFactory>()
            .Create("Commerce.Requests")
            .CreateCounter<long>("probe.scoped")
            .Add(1);

        using Meter unscoped = new("MassTransit");
        unscoped.CreateCounter<long>("probe.unscoped").Add(1);
        composite.Grpc.Meter.CreateCounter<long>("probe.composite").Add(1);

        foreach (MeterProvider provider in providers)
            provider.ForceFlush();

        Exporters(metrics, "probe.scoped").ShouldBe([Service]);
        Exporters(metrics, "probe.unscoped").ShouldBe([Process]);
        Exporters(metrics, "probe.composite").ShouldBe([Process]);

        // Each under its own name: the host's is its assembly's, as in a process of its own (§13.2).
        WebApplication service = composite.Hosts[Service];
        Named(service.Services.GetRequiredService<MeterProvider>().GetResource())
            .ShouldBe(service.Environment.ApplicationName);
        Named(composite.Telemetry.Meters.GetResource()).ShouldBe(typeof(CompositeHost).Assembly.GetName().Name);
    }

    [Fact]
    public async Task A_requests_duration_is_exported_by_each_host_that_served_one_and_not_by_the_process()
    {
        // §13.7's golden signals select this instrument by service (deploy/observability), and the hosting
        // layer makes its meter through the host's own factory.
        const string duration = "http.server.request.duration";

        Dictionary<string, Exported<Metric>> metrics = Pair.Append(Process).ToDictionary(
            name => name,
            _ => new Exported<Metric>());
        IConfigurationRoot configuration = world.Configuration(Pair);

        await using CompositeHost composite = CompositeWorld.Build(
            configuration,
            (name, host) => host.ConfigureOpenTelemetryMeterProvider(m => m.AddInMemoryExporter(metrics[name])),
            process => process.ConfigureOpenTelemetryMeterProvider(m => m.AddInMemoryExporter(metrics[Process])));

        using CancellationTokenSource shutdown = new();
        Task<int> run = composite.RunAsync(shutdown.Token);
        await CompositeWorld.ReadyAsync(configuration, run);

        foreach (string host in Pair)
            await AskAsync(configuration, host, $"/probe-{Guid.NewGuid():N}");

        foreach (WebApplication host in composite.Hosts.Values)
            host.Services.GetRequiredService<MeterProvider>().ForceFlush();

        composite.Telemetry.Meters.ForceFlush();

        Exporters(metrics, duration).ShouldBe(Pair, ignoreOrder: true);

        await shutdown.CancelAsync();
        (await run).ShouldBe(0);
    }

    [Fact]
    public async Task A_log_line_is_exported_once_by_the_host_that_wrote_it()
    {
        Dictionary<string, Exported<LogRecord>> logs = Pair.ToDictionary(name => name, _ => new Exported<LogRecord>());

        await using CompositeHost composite = CompositeWorld.Build(
            world.Configuration(Pair),
            (name, host) => host.ConfigureOpenTelemetryLoggerProvider(l => l.AddInMemoryExporter(logs[name])));

        string line = $"probe {Guid.NewGuid():N}";
        composite.Hosts[Service].Services
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger(nameof(ProcessTelemetryTests))
            .Log(LogLevel.Warning, new EventId(1), line, null, (state, _) => state);

        logs[Service].Snapshot().Count(log => log.FormattedMessage == line).ShouldBe(1);
        logs[Edge].Snapshot().ShouldNotContain(log => log.FormattedMessage == line);
    }

    [Fact]
    public async Task Each_host_reads_a_request_as_the_propagator_its_own_build_left_would()
    {
        await using CompositeHost composite = CompositeWorld.Build(world.Configuration(Pair));

        PropagationContext service = Read(composite, Service);
        service.ActivityContext.TraceId.ToHexString().ShouldBe(Sent);
        service.Baggage.GetBaggage("probe").ShouldBe("1");

        // The edge's Build chose trace context alone, which the request instrumentation reads nothing by (ADR-083).
        Read(composite, Edge).ShouldBe(default);
    }

    private static PropagationContext Read(CompositeHost composite, string host)
    {
        DefaultHttpContext context = new() { RequestServices = composite.Hosts[host].Services };
        context.Request.Headers["traceparent"] = TraceParent;
        context.Request.Headers["baggage"] = "probe=1";

        return Propagators.DefaultTextMapPropagator.Extract(
            default,
            context.Request,
            (request, name) => request.Headers[name]);
    }

    private static async Task AskAsync(IConfiguration configuration, string host, string path)
    {
        int port = HealthProbe.PortOf(CompositeHost.EndpointsOf(configuration, host))!.Value;

        using HttpClient client = new() { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        // Whatever the answer: the span is the request's, routed or not.
        using HttpResponseMessage answer = await client.GetAsync(
            new Uri(path, UriKind.Relative),
            TestContext.Current.CancellationToken);
    }

    private static List<Activity> Served(Exported<Activity> spans, string path) =>
    [
        .. spans.Snapshot().Where(span =>
            span.Kind == ActivityKind.Server && span.TagObjects.Any(tag => tag.Value is string value && value == path))
    ];

    private static IEnumerable<string> Exporters(Dictionary<string, Exported<Metric>> metrics, string instrument) =>
        metrics.Where(by => by.Value.Snapshot().Any(metric => metric.Name == instrument)).Select(by => by.Key);

    private static object? Named(Resource resource) =>
        resource.Attributes.Single(attribute => attribute.Key == "service.name").Value;

    /// <summary>What an in-memory exporter was handed, from whichever thread a host ended a span on.</summary>
    private sealed class Exported<T> : ICollection<T>
    {
        private readonly List<T> _items = [];

        public int Count
        {
            get
            {
                lock (_items)
                    return _items.Count;
            }
        }

        public bool IsReadOnly => false;

        public List<T> Snapshot()
        {
            lock (_items)
                return [.. _items];
        }

        public void Add(T item)
        {
            lock (_items)
                _items.Add(item);
        }

        public void Clear()
        {
            lock (_items)
                _items.Clear();
        }

        public bool Contains(T item) => Snapshot().Contains(item);

        public void CopyTo(T[] array, int arrayIndex) => Snapshot().CopyTo(array, arrayIndex);

        public bool Remove(T item)
        {
            lock (_items)
                return _items.Remove(item);
        }

        public IEnumerator<T> GetEnumerator() => Snapshot().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

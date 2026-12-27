using System.Collections.Concurrent;
using System.Diagnostics;
using Common.Infrastructure.Outbox;
using Common.Web;
using Shouldly;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>ADR-237 held on the spans the running composite host ends: each carries the host whose work
/// started it, and one no host started carries none.</summary>
[Collection(nameof(CompositeCollection))]
[Trait("Category", "Integration")]
public sealed class SpanHostTests(CompositeWorld world)
{
    private const string Currency = "EUR";
    private const string Edge = "gateway";
    private const string Catalog = "catalog-api";
    private const string Ordering = "ordering-api";

    // The sources of §13.2's instrumentations, as the spans they start name them.
    private const string Calls = "System.Net.Http";
    private const string Sql = "OpenTelemetry.Instrumentation.EntityFrameworkCore";
    private const string Redis = "OpenTelemetry.Instrumentation.StackExchangeRedis";
    private const string Bus = "MassTransit";

    private static readonly TimeSpan Ended = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_request_carries_the_host_whose_port_it_reached_and_its_caller_outside_carries_none()
    {
        using Spans spans = new();
        string service = $"/probe-{Guid.NewGuid():N}";
        string edge = $"/probe-{Guid.NewGuid():N}";

        await AskAsync(Catalog, service);
        await AskAsync(Edge, edge);

        Activity served = await spans.FirstAsync(span => Served(span, service), Ended);
        Activity atEdge = await spans.FirstAsync(span => Served(span, edge), Ended);

        Host(served).ShouldBe(Name(Catalog));
        Host(atEdge).ShouldBe(Name(Edge));

        // This suite's own client, which is no host's: unstamped, not given the name of the host it called.
        Activity asked = await spans.FirstAsync(span => span.SpanId == served.ParentSpanId, Ended);
        asked.Source.Name.ShouldBe(Calls);
        Host(asked).ShouldBeNull();
    }

    [Fact]
    public async Task A_consumers_spans_carry_the_host_that_consumed_and_not_the_one_that_published()
    {
        using Spans spans = new();
        ActivityTraceId trace = await PublishedAsync(spans);

        // ADR-036's price reaching Ordering, which the publish waited for: the receive and what it wrote.
        Activity written = await spans.FirstAsync(
            span => span.TraceId == trace && span.Source.Name == Sql && span.DisplayName == "Ordering",
            Ended);
        Activity received = await spans.FirstAsync(span => span.SpanId == written.ParentSpanId, Ended);
        Activity sent = await spans.FirstAsync(span => span.SpanId == received.ParentSpanId, Ended);

        received.Source.Name.ShouldBe(Bus);
        received.Kind.ShouldBe(ActivityKind.Consumer);
        Host(received).ShouldBe(Name(Ordering));
        Host(written).ShouldBe(Name(Ordering));

        sent.Kind.ShouldBe(ActivityKind.Producer);
        Host(sent).ShouldBe(Name(Catalog));
    }

    [Fact]
    public async Task A_background_passes_span_carries_the_host_whose_hosted_service_ran_it()
    {
        using Spans spans = new();
        ActivityTraceId trace = await PublishedAsync(spans);

        // §9.4's dispatcher, which every publishing host runs on the one source.
        Activity delivered = await spans.FirstAsync(
            span => span.TraceId == trace && span.Source.Name == OutboxDispatcher.ActivitySourceName,
            Ended);

        Host(delivered).ShouldBe(Name(Catalog));
    }

    [Fact]
    public async Task A_span_a_hosts_client_started_carries_that_host()
    {
        using Spans spans = new();
        ActivityTraceId trace = await PublishedAsync(spans);

        Activity proxied = await spans.FirstAsync(
            span => span.TraceId == trace && span.Source.Name == Calls,
            Ended);
        Activity queried = await spans.FirstAsync(
            span => span.TraceId == trace && span.Source.Name == Sql && span.DisplayName == "Catalog",
            Ended);

        // Started when the profiling session is drained, on a thread of the instrumentation's own.
        Activity cached = await spans.FirstAsync(
            span => span.TraceId == trace && span.Source.Name == Redis,
            Ended);

        Host(proxied).ShouldBe(Name(Edge));
        Host(queried).ShouldBe(Name(Catalog));
        Host(cached).ShouldBe(Name(Catalog));
    }

    [Fact]
    public async Task A_call_answered_in_process_leaves_the_callers_span_its_host_and_gives_the_owners_its_own()
    {
        // Two hosts beside the world's, whose provider is the process's and hears what they start.
        await using ProbePair pair = await ProbePair.StartAsync();
        using Spans spans = new();
        using ActivitySource source = new(ProbeService.Source);

        ActivitySpanId asking = default;
        ActivitySpanId later = default;
        string answering = string.Empty;

        await SpanHost.WithinAsync(
            pair.Caller,
            async () =>
            {
                using (Activity asked = source.StartActivity("asked").ShouldNotBeNull())
                {
                    asking = asked.SpanId;
                    answering = (await pair.Client(inProcess: true).DoAsync("span")).Value;
                }

                using Activity after = source.StartActivity("after").ShouldNotBeNull();
                later = after.SpanId;
            });

        Activity caller = await spans.FirstAsync(span => span.SpanId == asking, Ended);
        Activity owner = await spans.FirstAsync(span => span.SpanId.ToHexString() == answering, Ended);
        Activity resumed = await spans.FirstAsync(span => span.SpanId == later, Ended);

        // No client or server span marks a hop in process (ADR-227), so the owner's is the caller's child.
        owner.ParentSpanId.ShouldBe(caller.SpanId);
        Host(caller).ShouldBe(ProbePair.CallerName);
        Host(owner).ShouldBe(ProbePair.OwnerName);
        Host(resumed).ShouldBe(ProbePair.CallerName);
        pair.Counts.InProcess(Probe.Do.FullName).ShouldBe(1);
    }

    private async Task<ActivityTraceId> PublishedAsync(Spans spans)
    {
        using HttpClient edge = world.Edge(Guid.CreateVersion7(), "catalog:write inventory:admin orders:write");
        await world.PublishedAsync(edge, Currency);

        // ADR-083's root trace, which the publish and every consumer of it are in.
        Activity atEdge = await spans.FirstAsync(
            span => span.Kind == ActivityKind.Server && Tagged(span, "/api/v1/catalog/products"),
            Ended);

        return atEdge.TraceId;
    }

    private async Task AskAsync(string host, string path)
    {
        int port = HealthProbe.PortOf(CompositeHost.EndpointsOf(world.Running, host))!.Value;

        using HttpClient client = new() { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        // Whatever the answer: the span is the request's, routed or not.
        using HttpResponseMessage answer = await client.GetAsync(
            new Uri(path, UriKind.Relative),
            TestContext.Current.CancellationToken);
    }

    // The name the host's own providers export under, read as ADR-230's suite reads it and not from the stamp's owner.
    private string Name(string host) => world.Composite.Hosts[host].Environment.ApplicationName;

    private static string? Host(Activity span) => span.GetTagItem(SpanHost.Attribute) as string;

    private static bool Served(Activity span, string path) => span.Kind == ActivityKind.Server && Tagged(span, path);

    private static bool Tagged(Activity span, string value) =>
        span.TagObjects.Any(tag => tag.Value is string text && text == value);

    /// <summary>Every span that ends while this lives, as the process's exporter is handed it.</summary>
    /// <remarks>A listener that asks for no span, so the provider's sampler alone decides what exists
    /// (§13.2).</remarks>
    private sealed class Spans : IDisposable
    {
        private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);

        private readonly ConcurrentQueue<Activity> _ended = [];
        private readonly ActivityListener _listener;

        public Spans()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.None,
                ActivityStopped = _ended.Enqueue
            };

            ActivitySource.AddActivityListener(_listener);
        }

        /// <summary>The first ended span <paramref name="wanted"/> accepts, waited for.</summary>
        public async Task<Activity> FirstAsync(Func<Activity, bool> wanted, TimeSpan within)
        {
            DateTimeOffset until = DateTimeOffset.UtcNow + within;
            while (true)
            {
                if (_ended.FirstOrDefault(wanted) is { } span)
                    return span;

                if (DateTimeOffset.UtcNow >= until)
                    throw new TimeoutException($"No such span ended within {within}, of {_ended.Count} that did.");

                await Task.Delay(Poll, TestContext.Current.CancellationToken);
            }
        }

        public void Dispose() => _listener.Dispose();
    }
}

// Removed with: Catalog
using System.Diagnostics;
using Common.Infrastructure.Outbox;
using Shouldly;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>The spans of a product published through the gateway to Catalog.</summary>
public sealed partial class SpanHostTests
{
    private const string Currency = "EUR";
    private const string Catalog = "catalog-api";

    // The sources of §13.2's instrumentations, as the spans they start name them.
    private const string Sql = "OpenTelemetry.Instrumentation.EntityFrameworkCore";
    private const string Redis = "OpenTelemetry.Instrumentation.StackExchangeRedis";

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
}

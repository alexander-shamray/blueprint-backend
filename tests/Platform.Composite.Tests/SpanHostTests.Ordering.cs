// Removed with: Catalog, Ordering
using System.Diagnostics;
using Shouldly;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>The spans of a message Catalog publishes and Ordering consumes.</summary>
public sealed partial class SpanHostTests
{
    private const string Ordering = "ordering-api";
    private const string Bus = "MassTransit";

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
}

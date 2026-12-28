using Common.Application;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace Common.Infrastructure.Tests;

/// <summary>§13.6's per-lane gauges, over stats that answer and stats that throw.</summary>
public class OutboxMetricsTests
{
    private static readonly OutboxMeter Registered = new("Probe.Outbox");

    private static readonly string[] Gauges =
        ["outbox.oldest.age", "outbox.pending.count", "outbox.abandoned.count"];

    [Fact]
    public void Each_gauge_reports_every_lane_on_the_registered_meter()
    {
        using TestMeterFactory factory = new();
        using RecordedMeasurements measurements = new(factory, Registered.Name);
        _ = new OutboxMetrics(factory, Registered, new StubOutboxStats(), NullLogger<OutboxMetrics>.Instance);

        measurements.Collect();

        foreach (string gauge in Gauges)
        {
            // Every lane the enum declares, since a lane with no gauge has no alert, and spelled as the Lane column
            // stores it, which §9.4's dispatcher compares against.
            measurements
                .For(gauge)
                .Select(m => m.Tag("lane"))
                .ShouldBe(Enum.GetNames<OutboxLane>(), ignoreOrder: true, gauge);
        }

        Read(measurements, "outbox.oldest.age").ShouldBe((11, 12));
        Read(measurements, "outbox.pending.count").ShouldBe((41, 42));
        Read(measurements, "outbox.abandoned.count").ShouldBe((61, 62));
    }

    [Fact]
    public void A_failing_stats_read_yields_no_measurements_rather_than_throwing()
    {
        RecordingLogger logger = new();
        using TestMeterFactory factory = new();
        using RecordedMeasurements measurements = new(factory, Registered.Name);
        _ = new OutboxMetrics(factory, Registered, new ThrowingOutboxStats(), logger);

        Should.NotThrow(measurements.Collect);

        foreach (string gauge in Gauges)
            measurements.For(gauge).ShouldBeEmpty("a failing read must drop the series, not report one");

        // And it must say so, since a permanent failure and a quiet lane are both an absent series.
        logger.Errors.Count.ShouldBe(Gauges.Length, "one per gauge, carrying the exception");
        logger.Errors.ShouldAllBe(e => e is InvalidOperationException);
    }

    private static (double Broker, double Local) Read(RecordedMeasurements measurements, string gauge) =>
        (
            measurements.For(gauge).Single(m => m.Tag("lane") == nameof(OutboxLane.Broker)).Value,
            measurements.For(gauge).Single(m => m.Tag("lane") == nameof(OutboxLane.Local)).Value);

    /// <summary>A distinct number per lane and per question, so no value is read off the wrong call.</summary>
    private sealed class StubOutboxStats : IOutboxStats
    {
        public double OldestAgeSeconds(OutboxLane lane) => lane == OutboxLane.Broker ? 11 : 12;

        public int PendingCount(OutboxLane lane) => lane == OutboxLane.Broker ? 41 : 42;

        public int AbandonedCount(OutboxLane lane) => lane == OutboxLane.Broker ? 61 : 62;
    }

    /// <summary>Stands in for an unreachable database.</summary>
    private sealed class ThrowingOutboxStats : IOutboxStats
    {
        public double OldestAgeSeconds(OutboxLane lane) => throw new InvalidOperationException("database unreachable");

        public int PendingCount(OutboxLane lane) => throw new InvalidOperationException("database unreachable");

        public int AbandonedCount(OutboxLane lane) => throw new InvalidOperationException("database unreachable");
    }

    /// <summary>Records <c>Error</c> entries only, the level the claim is about.</summary>
    private sealed class RecordingLogger : ILogger<OutboxMetrics>
    {
        public List<Exception?> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error)
                Errors.Add(exception);
        }
    }
}

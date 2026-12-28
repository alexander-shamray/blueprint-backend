using Common.Infrastructure.Processes;
using Common.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace Common.Infrastructure.Tests;

/// <summary>§13.6's stuck-process gauge, over stats that answer and stats that throw.</summary>
public class ProcessMetricsTests
{
    private const string Gauge = "business.process.overdue";

    [Fact]
    public void Each_state_reports_only_the_time_past_its_own_limit()
    {
        // One age in both states, so what differs is the limit the process declares for each.
        StubStats stats = new(
            "probe",
            new() { ["Short"] = TimeSpan.FromSeconds(60), ["Long"] = TimeSpan.FromDays(3) },
            ageSeconds: 100);

        Read(stats).ShouldBe([("probe", "Short", 40), ("probe", "Long", 0)], ignoreOrder: true);
    }

    [Fact]
    public void Every_process_the_host_registers_is_reported_under_its_own_name()
    {
        // Two processes may name a state alike, and the name is what keeps their series apart.
        StubStats first = new("first", new() { ["Waiting"] = TimeSpan.FromSeconds(1) }, ageSeconds: 3);
        StubStats second = new("second", new() { ["Waiting"] = TimeSpan.FromSeconds(1) }, ageSeconds: 8);

        Read(first, second).ShouldBe([("first", "Waiting", 2), ("second", "Waiting", 7)], ignoreOrder: true);
    }

    [Fact]
    public void A_process_whose_read_fails_drops_every_state_of_its_own_and_no_other()
    {
        RecordingLogger logger = new();
        // The first state answers, so a partial series would be there to see.
        StubStats broken = new(
            "broken",
            new() { ["Answers"] = TimeSpan.Zero, ["Throws"] = TimeSpan.Zero },
            ageSeconds: 5);
        StubStats sound = new("sound", new() { ["Waiting"] = TimeSpan.Zero }, ageSeconds: 5);

        Read(logger, broken, sound).ShouldBe([("sound", "Waiting", 5)]);

        logger.Errors.ShouldHaveSingleItem().ShouldBeOfType<InvalidOperationException>();
    }

    [Fact]
    public void Registering_two_processes_registers_one_gauge_over_both()
    {
        ServiceCollection services = new();
        services.AddProcessStats(_ => new StubStats("first", [], ageSeconds: 0));
        services.AddProcessStats(_ => new StubStats("second", [], ageSeconds: 0));

        services.Count(d => d.ServiceType == typeof(ProcessMetrics)).ShouldBe(1);

        using ServiceProvider provider = services.BuildServiceProvider();
        provider.GetServices<IProcessStats>().Select(s => s.Process).ShouldBe(["first", "second"]);
    }

    private static List<(string? Process, string? State, double Seconds)> Read(params IProcessStats[] stats) =>
        Read(NullLogger<ProcessMetrics>.Instance, stats);

    private static List<(string? Process, string? State, double Seconds)> Read(
        ILogger<ProcessMetrics> logger,
        params IProcessStats[] stats)
    {
        using TestMeterFactory factory = new();
        using RecordedMeasurements measurements = new(factory, ProcessMetrics.MeterName);
        _ = new ProcessMetrics(factory, stats, logger);

        Should.NotThrow(measurements.Collect);

        return [.. measurements.For(Gauge).Select(m => (m.Tag("process"), m.Tag("state"), m.Value))];
    }

    private sealed class StubStats(string process, Dictionary<string, TimeSpan> limits, double ageSeconds)
        : IProcessStats
    {
        public string Process => process;

        public IReadOnlyDictionary<string, TimeSpan> Limits => limits;

        public double OldestAgeSeconds(string state) =>
            state == "Throws" ? throw new InvalidOperationException("database unreachable") : ageSeconds;
    }

    private sealed class RecordingLogger : ILogger<ProcessMetrics>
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

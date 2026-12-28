using System.Diagnostics.Metrics;
using Common.Infrastructure.Switching;
using Common.TestSupport;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Common.Infrastructure.Tests;

/// <summary>§13.6's QueueWithoutConsumer leaves out a queue this gauge names, so it names no other.</summary>
public class OperatorSwitchMetricsTests
{
    private const string Gauge = "messaging.endpoint.switched_off";
    private const string Queue = "switch-metric-probe";
    private const string OtherQueue = "switch-metric-other";

    private static ServiceProvider Build(OperatorSwitchTests.MutableSource source, IMeterFactory? factory)
    {
        IConfiguration configuration = new ConfigurationBuilder().Add(source).Build();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddOperatorSwitches(configuration);
        services.AddMassTransitTestHarness(x => x.UsingInMemory((context, cfg) =>
        {
            cfg.ConnectOperatorSwitch(context, new OperatorSwitchTests.TopologyRecorder().Create);
            cfg.SwitchedReceiveEndpoint(context, Queue, _ => { });
            cfg.SwitchedReceiveEndpoint(context, OtherQueue, _ => { });
        }));

        // The host's own registrations may bring a factory, and this suite decides whether there is one.
        foreach (ServiceDescriptor registered in services.Where(d => d.ServiceType == typeof(IMeterFactory)).ToList())
            services.Remove(registered);
        if (factory is not null)
            services.AddSingleton(factory);

        return services.BuildServiceProvider(validateScopes: true);
    }

    /// <summary>The queues one collection names, whatever the ones before it named.</summary>
    private static string?[] SwitchedOff(RecordedMeasurements measurements)
    {
        int before = measurements.For(Gauge).Count;
        measurements.Collect();
        return [.. measurements.For(Gauge).Skip(before).Select(m => m.Tag("queue"))];
    }

    [Fact]
    public async Task An_endpoint_switched_off_is_named_until_it_is_on_again()
    {
        using TestMeterFactory factory = new();
        using RecordedMeasurements measurements = new(factory, OperatorSwitchMetrics.MeterName);
        OperatorSwitchTests.MutableSource source = new();
        source.Set(Queue);
        await using ServiceProvider provider = Build(source, factory);

        // Building the bus is all a host does; nothing here resolves the metrics type.
        provider.GetRequiredService<IBusControl>();

        SwitchedOff(measurements).ShouldBe([Queue]);
        measurements.For(Gauge).ShouldAllBe(m => m.Value == 1);

        source.Set();
        SwitchedOff(measurements).ShouldBeEmpty();

        source.Set(OtherQueue);
        SwitchedOff(measurements).ShouldBe([OtherQueue]);
    }

    [Fact]
    public async Task A_name_that_is_no_endpoint_is_not_named()
    {
        using TestMeterFactory factory = new();
        using RecordedMeasurements measurements = new(factory, OperatorSwitchMetrics.MeterName);
        OperatorSwitchTests.MutableSource source = new();
        source.Set("a-worker-or-a-typo");
        await using ServiceProvider provider = Build(source, factory);

        provider.GetRequiredService<IBusControl>();

        SwitchedOff(measurements).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_bus_with_no_meter_factory_is_built_without_the_gauge()
    {
        OperatorSwitchTests.MutableSource source = new();
        source.Set(Queue);
        await using ServiceProvider provider = Build(source, factory: null);

        Should.NotThrow(provider.GetRequiredService<IBusControl>);
    }
}

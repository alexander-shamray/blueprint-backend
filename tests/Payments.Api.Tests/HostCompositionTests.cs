using Payments.Application;
using Payments.Infrastructure;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>ADR-250: what the API's half of the service's composition holds, over a <c>ServiceCollection</c>.</summary>
public class HostCompositionTests
{
    [Fact]
    public void The_api_host_runs_the_loops_it_ran_as_the_only_host()
    {
        // Recorded from the composition before it took a host; a loop that moves is a decision, so it fails here.
        // Unsorted: registration order is start order and its reverse stop order, which DependencyInjection.cs
        // states is behaviour (the dispatcher after the bus, the purge last).
        string[] loops =
        [
            .. Composed()
                .Where(d => d.ServiceType == typeof(IHostedService))
                .Select(d => d.ImplementationType?.Name ?? "(factory)")
        ];

        loops.ShouldBe(
        [
            "MessageTypeMapValidator",
            "MetricsInitialiser",
            "HealthCheckPublisherHostedService",
            "MassTransitHostedService",
            "OutboxWakeValidator`1",
            "OutboxDispatcher",
            "RetentionPurgeService"
        ]);
    }

    [Fact]
    public void The_api_host_holds_the_bus()
    {
        Composed().ShouldContain(d => d.ServiceType == typeof(IBusControl));
    }

    private static ServiceCollection Composed()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Payments"] =
                        "Server=payments-sql.invalid;Database=Payments;User Id=sa;Password=not-a-real-password",
                    ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@payments-rabbit.invalid:5672"
                })
            .Build();

        ServiceCollection services = new();
        services.AddPaymentsApplication(PaymentsHost.Api);
        services.AddPaymentsInfrastructure(configuration, PaymentsHost.Api);
        return services;
    }
}

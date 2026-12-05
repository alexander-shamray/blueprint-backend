extern alias Worker;

using System.Reflection;
using Common.Application;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Switching;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace Payments.Worker.Tests;

/// <summary>ADR-242: what the worker's half of the service's composition holds, and what it leaves the API.</summary>
public class HostCompositionTests(HostCompositionTests.Factory factory) : IClassFixture<HostCompositionTests.Factory>
{
    /// <summary>The production registrations, read before the base factory takes the loops off the timer.</summary>
    public sealed class Factory() : PaymentsWorkerFactory(HostSmokeTests.UnreachableSql)
    {
        public IReadOnlyList<ServiceDescriptor> Registered { get; private set; } = [];

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            builder.ConfigureServices(services => Registered = [.. services]);
            base.ConfigureWebHost(builder);
        }
    }

    private IReadOnlyList<ServiceDescriptor> Registered
    {
        get
        {
            _ = factory.Services;
            return factory.Registered;
        }
    }

    [Fact]
    public void The_worker_takes_no_bus_and_none_of_the_apis_loops()
    {
        Registered.ShouldNotContain(d => d.ServiceType == typeof(IBusControl));
        Registered.ShouldNotContain(d => d.ImplementationType == typeof(OutboxDispatcher));
        Registered.ShouldNotContain(d => d.ImplementationType == typeof(RetentionPurgeService));
    }

    [Fact]
    public void The_worker_keeps_no_handler()
    {
        // Each handler needs the channels only the API registers; one left here fails the host under ValidateOnBuild.
        Registered.ShouldNotContain(d =>
            d.ServiceType.IsGenericType &&
            PluggableInterfaces.All.Contains(d.ServiceType.GetGenericTypeDefinition()));
    }

    [Fact]
    public void Every_loop_the_worker_runs_is_a_switched_worker()
    {
        Type[] loops =
        [
            .. Registered
                .Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType is not null)
                .Select(d => d.ImplementationType!)
                .Where(t => typeof(BackgroundService).IsAssignableFrom(t))
        ];

        loops.ShouldNotBeEmpty("the predicate must see this host's loops, or the assertion below proves nothing");
        loops.ShouldAllBe(
            t => typeof(ISwitchedWorker).IsAssignableFrom(t),
            "a loop outside SwitchedPollingWorker has no pass an operator could ever be given a switch for (ADR-113)");
    }

    [Fact]
    public void The_worker_references_the_services_layers_and_neither_other_host()
    {
        string[] references =
        [
            .. typeof(Worker::Program).Assembly.GetReferencedAssemblies()
                .Select(a => a.Name!)
                .Where(n => n.StartsWith("Payments.", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
        ];

        references.ShouldBe(["Payments.Application", "Payments.Infrastructure"]);
    }
}

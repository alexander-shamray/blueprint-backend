extern alias Worker;

using System.Reflection;
using Common.Application;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Switching;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Payments.Application.Intents.EndAttempt;
using Payments.Application.Intents.RecordTakenAfterEnd;
using Payments.Application.Intents.StartPayment;
using Payments.Application.Provider;
using Payments.Application.Reconciliation.EndUnansweredChecks;
using Payments.Application.Reconciliation.ReconcilePayment;
using Payments.Infrastructure.Provider;
using Payments.Infrastructure.Reconciliation;
using Payments.Infrastructure.Retention;
using Shouldly;
using Xunit;

namespace Payments.Worker.Tests;

/// <summary>ADR-250: what the worker's half of the service's composition holds, and what it leaves the API.</summary>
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
    public void The_worker_keeps_the_handlers_its_loops_dispatch()
    {
        // ADR-252, ADR-253: the loop dispatches the first, which re-issues Start through the command the bus's
        // dispatches, and ends a cancelled payment's checks through the third.
        Registered.ShouldContain(d =>
            d.ServiceType == typeof(ICommandHandler<ReconcilePaymentCommand, Result<string>>));
        Registered.ShouldContain(d =>
            d.ServiceType == typeof(ICommandHandler<StartPaymentCommand, Result<StartedPayment>>));
        Registered.ShouldContain(d =>
            d.ServiceType == typeof(ICommandHandler<RecordTakenAfterEndCommand, Result<bool>>));
        Registered.ShouldContain(d =>
            d.ServiceType == typeof(ICommandHandler<EndUnansweredChecksCommand, Result<string>>));
        Registered.ShouldContain(d =>
            d.ServiceType == typeof(ICommandHandler<SettleUnansweredAttemptCommand, Result>));
        Registered.ShouldContain(d => d.ServiceType == typeof(IPaymentChannels));
    }

    [Fact]
    public void The_worker_holds_nothing_the_bus_would_call()
    {
        Type[] busFacing = [typeof(IIntegrationEventHandler<>), typeof(ICommandMessageMapper<,>)];

        Registered.ShouldNotContain(d =>
            d.ServiceType.IsGenericType && busFacing.Contains(d.ServiceType.GetGenericTypeDefinition()));
    }

    [Fact]
    public void The_worker_reads_the_operator_switch()
    {
        factory.Services.GetRequiredService<OperatorSwitches>().ShouldNotBeNull();
    }

    [Fact]
    public void The_worker_leaves_the_channel_coverage_check_to_the_api()
    {
        // One report of a dropped channel is enough, and both hosts are given the same channels.
        Registered.ShouldNotContain(d => d.ImplementationType == typeof(ChannelCoverageCheck));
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
    public void Every_loop_the_worker_runs_is_handed_the_hosts_switches()
    {
        Type[] loops =
        [
            .. Registered
                .Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType is not null)
                .Select(d => d.ImplementationType!)
                .Where(t => typeof(ISwitchedWorker).IsAssignableFrom(t))
        ];

        loops.ShouldBe([typeof(PaymentsRetentionService), typeof(ReconciliationWorker)], ignoreOrder: true);

        // A loop built with no switches runs whatever an operator lists, and reports healthy (ADR-113).
        loops.ShouldAllBe(t => t.GetConstructors().Single().GetParameters()
            .Any(p => p.ParameterType == typeof(OperatorSwitches)));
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

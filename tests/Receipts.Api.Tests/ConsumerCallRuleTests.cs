using Receipts.TestSupport;
using Common.TestSupport;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Receipts.Infrastructure.Messaging;
using Shouldly;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>ADR-017's rule over this host's composition: a consumer's synchronous call is declared (§9.7).</summary>
public class ConsumerCallRuleTests(ConsumerCallRuleTests.ComposedFactory factory)
    : IClassFixture<ConsumerCallRuleTests.ComposedFactory>
{
    /// <summary>The host as <c>Program</c> composes it, captured before the base factory replaces anything.</summary>
    public sealed class ComposedFactory()
        : ReceiptsApiFactory(HostSmokeTests.UnreachableSql, HostSmokeTests.UnreachableRabbit)
    {
        private IReadOnlyList<ServiceDescriptor> _composition = [];

        public IReadOnlyList<ServiceDescriptor> Composition
        {
            get
            {
                _ = Services;
                return _composition;
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureServices(services => _composition = [.. services, .. services.SelectMany(Seen)]);
            base.ConfigureWebHost(builder);
        }

        // The rule finds a consumer by MassTransit's interface, so each of Wolverine's stands behind one.
        private static IEnumerable<ServiceDescriptor> Seen(ServiceDescriptor registered) =>
            registered.ServiceType.IsAssignableTo(typeof(IEventConsumer))
                ? [ServiceDescriptor.Scoped(
                    typeof(Consumer<>).MakeGenericType(registered.ServiceType),
                    typeof(Consumer<>).MakeGenericType(registered.ServiceType))]
                : [];
    }

    /// <summary>A consumer by the name the rule knows, taking the one that consumes and so reaching what it does.</summary>
    private sealed class Consumer<TConsumer>(TConsumer consumer) : IConsumer
    {
        public TConsumer Inner => consumer;
    }

    private static readonly System.Reflection.Assembly Host = typeof(Program).Assembly;

    [Fact]
    public void Every_synchronous_call_a_consumer_reaches_is_declared()
    {
        // The fiscal channel is the issuing worker's to call (ADR-357), so no consumer spends an exception.
        ConsumerCallRule.Offenders(factory.Composition, Host, []).ShouldBeEmpty();
    }

    [Fact]
    public void The_rule_above_is_looking_at_this_hosts_consumers_and_clients()
    {
        // The floor: an offender list is as green over an empty composition.
        ConsumerCallRule.Consumers(factory.Composition, Host).ShouldNotBeEmpty();

        // Named, so a client this host gains is seen here before a consumer can reach it.
        Names(ConsumerCallRule.Clients(factory.Composition, Host)).ShouldBe(["FiscalChannels", "HttpClient"]);
    }

    private static string[] Names(IEnumerable<Type> types) => [.. types.Select(type => type.Name)];
}

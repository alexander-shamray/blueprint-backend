using Exchange.TestSupport;
using Common.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Registration = Exchange.Infrastructure.Erp.DependencyInjection;

namespace Exchange.Api.Tests;

/// <summary>ADR-017's rule over this host's composition: a consumer's synchronous call is declared (§9.7).</summary>
public class ConsumerCallRuleTests(ConsumerCallRuleTests.ComposedFactory factory)
    : IClassFixture<ConsumerCallRuleTests.ComposedFactory>
{
    /// <summary>The host as <c>Program</c> composes it, captured before the base factory replaces anything.</summary>
    public sealed class ComposedFactory()
        : ExchangeApiFactory(HostSmokeTests.UnreachableSql, HostSmokeTests.UnreachableRabbit)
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
            // On, since a host that exchanges with nobody registers no client for a consumer to reach.
            builder
                .UseSetting(Registration.ModeKey, Registration.Http)
                .UseSetting(Registration.BaseUrlKey, "https://erp.invalid")
                .UseSetting(Registration.ApiKeyKey, "not-a-real-key")
                .UseSetting(Registration.SellerKey, "0199e0a0-0000-7000-8000-000000000001")
                .UseSetting(Registration.CatalogBaseUrlKey, "http://catalog.invalid")
                .UseSetting(Registration.InventoryBaseUrlKey, "http://inventory.invalid")
                .UseSetting("Identity:Client:ClientId", "exchange-api")
                .UseSetting("Identity:Client:ClientSecret", "not-a-real-secret")
                .UseSetting("Identity:Client:Scope", "commerce-api");
            builder.ConfigureServices(services => _composition = [.. services]);
            base.ConfigureWebHost(builder);
        }
    }

    private static readonly System.Reflection.Assembly Host = typeof(Program).Assembly;

    [Fact]
    public void Every_synchronous_call_a_consumer_reaches_is_declared()
    {
        ConsumerCallRule.Offenders(factory.Composition, Host, []).ShouldBeEmpty();
    }

    [Fact]
    public void The_rule_above_is_looking_at_this_hosts_consumers_and_clients()
    {
        // The floor: an offender list is as green over an empty composition.
        ConsumerCallRule.Consumers(factory.Composition, Host).ShouldNotBeEmpty();

        // Named, so a client this host gains is seen here before a consumer can reach it.
        Names(ConsumerCallRule.Clients(factory.Composition, Host)).ShouldBe(
            ["CachingTokenClient", "HttpClient", "ICatalogImports", "IErpConnector", "IStockImports"]);
    }

    private static string[] Names(IEnumerable<Type> types) => [.. types.Select(type => type.Name)];
}

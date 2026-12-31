using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Gateway.Api.Tests;

/// <summary>A route an operator switches off answers §10.5's 503 at the edge, each one (ADR-116).</summary>
public sealed partial class SuspendedRouteTests(StubDestination stub) : IClassFixture<StubDestination>
{
    /// <summary>ADR-104 keeps four services on, so a route to one cannot carry the switch.</summary>
    [Fact]
    public void Every_route_to_any_other_cluster_refuses_the_switch_at_startup()
    {
        RouteConfiguration[] routes =
            [.. ReadRoutes().Where(r => !SuspendedRoute.SuspendableClusters.Contains(r.ClusterId))];
        routes.ShouldNotBeEmpty("with no other route there is nothing to hold to the rule");

        foreach (RouteConfiguration route in routes)
        {
            using SwitchedOffFactory factory = new(stub.Address, route.Id);

            InvalidOperationException thrown =
                Should.Throw<InvalidOperationException>(() => _ = factory.Services, route.Id);

            // ToString, since YARP wraps the filter's exception.
            thrown.ToString().ShouldContain(route.Id);
            thrown.ToString().ShouldContain("ADR-104");
        }
    }

    private static IReadOnlyList<RouteConfiguration> ReadRoutes()
    {
        using GatewayFactory factory = new();

        return RouteConfiguration.ReadAll(factory.Services.GetRequiredService<IConfiguration>());
    }

    private sealed class SwitchedOffFactory(string destination, string routeId) : StubbedGatewayFactory(destination)
    {
        protected override IEnumerable<KeyValuePair<string, string>> AdditionalSettings =>
        [
            .. base.AdditionalSettings,
            new($"ReverseProxy:Routes:{routeId}:Metadata:{SuspendedRoute.MetadataKey}", bool.TrueString)
        ];
    }
}

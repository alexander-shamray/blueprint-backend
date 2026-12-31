using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Yarp.ReverseProxy;
using Yarp.ReverseProxy.Model;

namespace Gateway.Api.Tests;

/// <summary>What a path answers while the service behind it is not running (§10.2).</summary>
public sealed class StoppedDestinationTests
{
    [Fact]
    public async Task A_stopped_service_answers_502_before_its_health_checks_have_marked_it()
    {
        using Socket stopped = Refusing();
        using StubbedGatewayFactory factory = new(Address(stopped));
        using HttpClient client = factory.CreateClient();

        (await StatusAsync(client)).ShouldBe(HttpStatusCode.BadGateway);
    }

    /// <summary>YARP's default policy forwards to an unhealthy destination where the cluster has no other.</summary>
    [Fact]
    public async Task A_stopped_service_answers_502_once_its_health_checks_have_marked_it()
    {
        using Socket stopped = Refusing();
        using HealthCheckedGatewayFactory factory = new(Address(stopped));
        using HttpClient client = factory.CreateClient();

        // The probes run on YARP's own timer, so the mark is waited for rather than timed.
        var waited = Stopwatch.StartNew();
        while (ActiveHealth(factory) != DestinationHealth.Unhealthy && waited.Elapsed < TimeSpan.FromSeconds(60))
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);

        ActiveHealth(factory).ShouldBe(DestinationHealth.Unhealthy);
        (await StatusAsync(client)).ShouldBe(HttpStatusCode.BadGateway);
    }

    private static DestinationHealth ActiveHealth(StubbedGatewayFactory factory)
    {
        factory.Services.GetRequiredService<IProxyStateLookup>().TryGetCluster("catalog", out ClusterState? cluster)
            .ShouldBeTrue();

        return cluster!.Destinations["d1"].Health.Active;
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client)
    {
        using HttpResponseMessage response =
            await client.GetAsync("/api/v1/catalog/products", TestContext.Current.CancellationToken);

        return response.StatusCode;
    }

    /// <summary>A loopback port held and never listened on: it refuses a connection, and no other suite's host can
    /// take it meanwhile, as one took a port this closed.</summary>
    private static Socket Refusing()
    {
        Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        return socket;
    }

    private static string Address(Socket socket) => $"http://127.0.0.1:{((IPEndPoint)socket.LocalEndPoint!).Port}";

    /// <summary>Catalog's cluster checked as it ships, but for a shorter interval.</summary>
    private sealed class HealthCheckedGatewayFactory(string destination) : StubbedGatewayFactory(destination)
    {
        protected override IEnumerable<KeyValuePair<string, string>> AdditionalSettings =>
        [
            .. base.AdditionalSettings.Where(s => s.Key != "ReverseProxy:Clusters:catalog:HealthCheck:Active:Enabled"),
            new("ReverseProxy:Clusters:catalog:HealthCheck:Active:Interval", "00:00:00.5")
        ];
    }
}

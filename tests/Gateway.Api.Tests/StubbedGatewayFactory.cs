using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Gateway.Api.Tests;

/// <summary>The gateway with every cluster pointed at one <see cref="StubDestination"/>, and
/// <see cref="ProbeRoute"/>'s routes beside the shipped ones.</summary>
/// <remarks>Every health check off, or a disposed <see cref="StubDestination"/> fails later requests.</remarks>
public class StubbedGatewayFactory(string destination) : GatewayFactory
{
    /// <summary>The shipped file's, read once, since a read builds a host.</summary>
    private static readonly Lazy<string[]> Clusters = new(() =>
    {
        using GatewayFactory shipped = new();

        return
        [
            .. shipped.Services
                .GetRequiredService<IConfiguration>()
                .GetSection("ReverseProxy:Clusters")
                .GetChildren()
                .Select(cluster => cluster.Key)
        ];
    });

    protected override IEnumerable<KeyValuePair<string, string>> AdditionalSettings =>
    [
        .. Clusters.Value.SelectMany(cluster => new KeyValuePair<string, string>[]
        {
            new($"ReverseProxy:Clusters:{cluster}:Destinations:d1:Address", destination),
            new($"ReverseProxy:Clusters:{cluster}:HealthCheck:Active:Enabled", "false")
        }),
        .. ProbeRoute.Settings(destination)
    ];
}

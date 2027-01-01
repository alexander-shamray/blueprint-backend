// Removed with: Ordering
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.DependencyInjection;

namespace Web.Bff.Tests;

/// <summary>The stub of Ordering.</summary>
public partial class BffFactory
{
    public Uri? OrderingAddress { get; set; }

    partial void PointAtOrdering(IServiceCollection services, ref bool stubbed)
    {
        if (OrderingAddress is not { } address)
            return;

        services.Configure<GrpcClientFactoryOptions>(RegularPurchasesHop.ClientName, o => o.Address = address);
        stubbed = true;
    }
}

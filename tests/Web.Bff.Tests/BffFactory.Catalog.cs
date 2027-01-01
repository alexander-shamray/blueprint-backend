// Removed with: Catalog
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.DependencyInjection;

namespace Web.Bff.Tests;

/// <summary>The stub of Catalog.</summary>
public partial class BffFactory
{
    public Uri? PricingAddress { get; set; }

    partial void PointAtCatalog(IServiceCollection services, ref bool stubbed)
    {
        if (PricingAddress is not { } address)
            return;

        services.Configure<GrpcClientFactoryOptions>(PricingHop.ClientName, o => o.Address = address);
        stubbed = true;
    }
}

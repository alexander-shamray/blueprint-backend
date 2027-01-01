// Removed with: Inventory
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.DependencyInjection;

namespace Web.Bff.Tests;

/// <summary>The stub of Inventory.</summary>
public partial class BffFactory
{
    public Uri? StockAddress { get; set; }

    partial void PointAtInventory(IServiceCollection services, ref bool stubbed)
    {
        if (StockAddress is not { } address)
            return;

        services.Configure<GrpcClientFactoryOptions>(StockHop.ClientName, o => o.Address = address);
        stubbed = true;
    }
}

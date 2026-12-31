// Removed with: Catalog, Ordering
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Shipping.Application.Addresses;
using Shipping.Domain.Shipments;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>The cases Shipping's own client drives (ADR-227).</summary>
public sealed partial class InProcessParityTests
{
    static partial void AddShipping(List<ParityCase> cases)
    {
        cases.Add(new(
            GetDeliveryAddress,
            "a placed order's address is read by the service account the realm gave the permission",
            "1 Test Street",
            async (world, _, _) => await AddressAsync(world, await world.OrderedAsync())));
        cases.Add(new(
            GetDeliveryAddress,
            "a service account the realm gave no permission is refused by the owner's policy",
            "PermissionDenied: ",
            async (world, _, _) =>
            {
                Guid order = await world.OrderedAsync();
                CompositeWorld.Grant("shipping-worker");
                try
                {
                    return await AddressAsync(world, order);
                }
                catch (AddressSourceRefusedException refused) when (refused.InnerException is RpcException ended)
                {
                    return $"{ended.StatusCode}: {ended.Status.Detail}";
                }
                finally
                {
                    CompositeWorld.Grant("shipping-worker", CompositeWorld.DeliveryAddress);
                }
            }));
        cases.Add(new(
            GetDeliveryAddress,
            "an order that does not exist is not found",
            nameof(AddressLookup.NoSuchOrder),
            (world, _, _) => AddressAsync(world, Guid.CreateVersion7())));
    }

    // Shipping's own port over its client, which is the only caller the read has (ADR-052).
    private static async Task<string> AddressAsync(CompositeWorld world, Guid order)
    {
        await using AsyncServiceScope scope = world.Composite.Hosts["shipping-worker"].Services.CreateAsyncScope();
        AddressLookup lookup = await scope.ServiceProvider
            .GetRequiredService<IDeliveryAddressSource>()
            .GetAsync(new OrderId(order), TestContext.Current.CancellationToken);

        return lookup.ToString();
    }
}

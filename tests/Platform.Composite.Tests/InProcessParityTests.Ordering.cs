// Removed with: Ordering
extern alias WebBff;

using Microsoft.Extensions.DependencyInjection;
using WebBff::Ordering.Purchases.V1;
using WebBff::Web.Bff;
using WebBff::Web.Bff.Assistant;
using RegularPurchasesClient = WebBff::Ordering.Purchases.V1.RegularPurchases.RegularPurchasesClient;

namespace Platform.Composite.Tests;

/// <summary>The cases on Ordering's regular purchases (ADR-365, ADR-227).</summary>
public sealed partial class InProcessParityTests
{
    public const string GetDeliveryAddress = "/ordering.delivery.v1.DeliveryAddresses/Get";

    public const string GetRegularPurchases = "/ordering.purchases.v1.RegularPurchases/Get";

    static partial void AddOrdering(List<ParityCase> cases)
    {
        cases.Add(new(
            GetRegularPurchases,
            "a buyer's turn reads the buyer's own profile",
            "\"recorded\": true",
            (world, _, run) => RegularPurchasesAsync(world, run, "orders:write")));
        cases.Add(new(
            GetRegularPurchases,
            "a turn whose token lacks the permission is refused by the owner's policy",
            "PermissionDenied: ",
            (world, _, run) => RegularPurchasesAsync(world, run)));
    }

    // The address read has one caller (ADR-052) and is of an order for a published product, so a tree without
    // either host has no call to compare.
    static partial void AddUncalled(List<string> methods)
    {
        if (HostTable.All.Count(row => row.Key is "shipping-worker" or "catalog-api") < 2)
            methods.Add(GetDeliveryAddress);
    }

    // Inside no request, as a turn is by the time its tool is called (ADR-365).
    private static async Task<string> RegularPurchasesAsync(
        CompositeWorld world,
        Run run,
        params string[] permissions) =>
        Shown(await world.Composite.Hosts["web-bff"].Services.GetRequiredService<TurnCredential>().Under(
            CompositeWorld.BuyerToken(run.Buyer, permissions),
            () => BffClient<RegularPurchasesClient>(world, RegularPurchasesHop.ClientName)
                .GetAsync(new GetRegularPurchasesRequest())
                .ResponseAsync));
}

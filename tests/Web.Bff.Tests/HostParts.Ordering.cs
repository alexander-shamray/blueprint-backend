// Removed with: Ordering
namespace Web.Bff.Tests;

internal sealed partial class HostParts
{
    static partial void AddOrdering(HostParts parts)
    {
        parts.Clients.AddRange(["OrderingRegularPurchases", "RegularPurchasesClient", "RegularPurchasesTool"]);
        parts.Hops.Add(RegularPurchasesHop.ResilienceOptionsName);
    }
}

// Removed with: Ordering
using Grpc.Net.ClientFactory;
using Ordering.Purchases.V1;

namespace Web.Bff.Assistant;

/// <summary>The scan's read of the profile Ordering keeps, over ADR-365's hop.</summary>
internal sealed class OrderingRegularPurchases(GrpcClientFactory clients) : IRegularPurchases
{
    // A scan without the list still finds products, so Ordering's outage is said and is no refusal.
    public async Task<(RegularPurchasesRead Read, IReadOnlyList<RegularProduct> Products)> ReadAsync(
        CancellationToken ct)
    {
        try
        {
            IReadOnlyList<RegularProduct>? named = await RegularPurchaseList.NamedAsync(
                clients.CreateClient<RegularPurchases.RegularPurchasesClient>(RegularPurchasesHop.ClientName),
                ct);

            return named is null ? (RegularPurchasesRead.SwitchedOff, []) : (RegularPurchasesRead.Read, named);
        }
        catch (Exception e) when (e is not OperationCanceledException && !ct.IsCancellationRequested)
        {
            return (RegularPurchasesRead.Unavailable, []);
        }
    }
}

// Removed with: Catalog
namespace Web.Bff.Tests;

internal sealed partial class HostParts
{
    static partial void AddCatalog(HostParts parts)
    {
        parts.Writes.AddRange(["Quote", "IssueProductImageUpload"]);
        parts.Clients.AddRange(["PricingClient", "ProductTools"]);
        parts.Hops.Add(PricingHop.ResilienceOptionsName);
    }
}

// Removed with: Inventory
namespace Web.Bff.Tests;

internal sealed partial class HostParts
{
    static partial void AddInventory(HostParts parts)
    {
        parts.Clients.AddRange(["StockClient", "StockTool"]);
        parts.Hops.Add(StockHop.ResilienceOptionsName);
    }
}

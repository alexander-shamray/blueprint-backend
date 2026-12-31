// Removed with: Inventory
extern alias WebBff;

using WebBff::Inventory.Stock.V1;
using WebBff::Web.Bff;
using StockClient = WebBff::Inventory.Stock.V1.Stock.StockClient;

namespace Platform.Composite.Tests;

/// <summary>The cases on Inventory's availability read (ADR-154, ADR-227).</summary>
public sealed partial class InProcessParityTests
{
    public const string GetAvailability = "/inventory.stock.v1.Stock/GetAvailability";

    static partial void AddInventory(List<ParityCase> cases)
    {
        cases.Add(new(
            GetAvailability,
            "a stocked product is available",
            "\"inStock\": true",
            (world, seed, _) => AvailabilityAsync(world, seed.Product)));
        cases.Add(new(
            GetAvailability,
            "an id that is no GUID is the caller's error",
            "InvalidArgument: product_id[0] is not a GUID.",
            (world, _, _) => AvailabilityAsync(world, NotAGuid)));
        cases.Add(new(
            GetAvailability,
            "more ids than the owner's validator allows",
            "InvalidArgument: ProductIds",
            (world, _, _) => AvailabilityAsync(
                world,
                [.. Enumerable.Range(0, 101).Select(_ => (object)Guid.CreateVersion7())])));
    }

    private static async Task<string> AvailabilityAsync(CompositeWorld world, params object[] products)
    {
        GetAvailabilityRequest request = new();
        request.ProductId.AddRange(products.Select(product => product.ToString()));

        return Shown(await BffClient<StockClient>(world, StockHop.ClientName).GetAvailabilityAsync(request));
    }
}

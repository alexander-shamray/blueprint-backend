// Removed with: Inventory
using System.Net.Http.Json;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>What Inventory adds to a product the world publishes.</summary>
public sealed partial class CompositeWorld
{
    static partial void AddStock(List<Func<HttpClient, Guid, Task>> follows, List<string> permissions)
    {
        permissions.Add("inventory:admin");
        follows.Add(async (edge, product) =>
        {
            HttpResponseMessage stocked = await edge.PutAsJsonAsync(
                $"/api/v1/inventory/stock/{product}",
                new { onHand = 10 },
                TestContext.Current.CancellationToken);
            stocked.EnsureSuccessStatusCode();
        });
    }
}

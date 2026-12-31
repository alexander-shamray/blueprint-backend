// Removed with: Catalog, Ordering
using System.Net.Http.Json;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>What Ordering adds to a product the world publishes, and the orders placed for one.</summary>
public sealed partial class CompositeWorld
{
    private Lazy<Task<Guid>>? _order;

    /// <summary>One order for the seeded product, placed once for the suites that read it.</summary>
    public Task<Guid> OrderedAsync() =>
        LazyInitializer.EnsureInitialized(ref _order, () => new Lazy<Task<Guid>>(OrderSeedAsync)).Value;

    /// <summary>Places an order for one <paramref name="product"/> as the buyer <paramref name="edge"/> is.</summary>
    public static async Task<Guid> PlacedAsync(HttpClient edge, Guid product, string currency)
    {
        ArgumentNullException.ThrowIfNull(edge);
        CancellationToken ct = TestContext.Current.CancellationToken;

        HttpResponseMessage placed = await edge.PostAsJsonAsync(
            "/api/v1/orders",
            new
            {
                commandId = Guid.CreateVersion7(),
                items = new[] { new { productId = product, quantity = 1 } },
                shippingAddress = new
                {
                    line1 = "1 Test Street",
                    line2 = (string?)null,
                    city = "Almaty",
                    postalCode = "050000",
                    country = "KZ"
                },
                currency
            },
            ct);

        if (!placed.IsSuccessStatusCode)
            throw new InvalidOperationException(await placed.Content.ReadAsStringAsync(ct));

        return await placed.Content.ReadFromJsonAsync<Guid>(ct);
    }

    private async Task<Guid> OrderSeedAsync()
    {
        Seed seed = await SeededAsync();
        using HttpClient edge = Edge(seed.Buyer, "orders:write");

        return await PlacedAsync(edge, seed.Product, seed.Currency);
    }

    partial void AddPrice(List<Func<HttpClient, Guid, Task>> follows) =>
        follows.Add(async (_, product) =>
        {
            DateTimeOffset until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);
            while (!await AnyAsync("Ordering", "SELECT 1 FROM ordering.ProductPrices WHERE ProductId = @p0", product))
            {
                if (DateTimeOffset.UtcNow >= until)
                    throw new TimeoutException("The product's price did not reach Ordering.");

                await Task.Delay(TimeSpan.FromMilliseconds(250), TestContext.Current.CancellationToken);
            }
        });
}

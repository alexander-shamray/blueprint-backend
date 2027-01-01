// Removed with: Catalog
using System.Net.Http.Json;
using Catalog.TestSupport;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>What Catalog's host needs to start, and the product the world publishes through it.</summary>
public sealed partial class CompositeWorld
{
    static partial void AddCatalog(List<(string Host, string Key, string Value)> settings)
    {
        settings.AddRange([.. ImageStore("catalog-api"), .. ImageStore("web-bff")]);
        settings.Add(("catalog-api", "ProductImages:Store:PublicBaseUrl", FakeProductImageStore.PublicBase));
    }

    // ADR-106's store, which a host that names it validates at start; nothing here stores or signs an image.
    private static IEnumerable<(string Host, string Key, string Value)> ImageStore(string host) =>
    [
        (host, "ProductImages:Store:Endpoint", "https://store.invalid"),
        (host, "ProductImages:Store:Bucket", "images"),
        (host, "ProductImages:Store:Region", "us-east-1"),
        (host, "ProductImages:Store:AccessKey", "not-a-real-key"),
        (host, "ProductImages:Store:SecretKey", NotASecret)
    ];

    static partial void SecondIsCatalogs(ref string host) => host = "catalog-api";

    static partial void AddPublish(List<Func<HttpClient, string, Task<Guid>>> publishes, List<string> permissions)
    {
        permissions.Add("catalog:write");
        publishes.Add(async (edge, currency) =>
        {
            CancellationToken ct = TestContext.Current.CancellationToken;

            HttpResponseMessage published = await edge.PostAsJsonAsync(
                "/api/v1/catalog/products",
                new
                {
                    commandId = Guid.CreateVersion7(),
                    name = "Walnut desk lamp",
                    imageKey = (string?)null,
                    amount = 19.90m,
                    currency
                },
                ct);
            published.EnsureSuccessStatusCode();

            return await published.Content.ReadFromJsonAsync<Guid>(ct);
        });
    }
}

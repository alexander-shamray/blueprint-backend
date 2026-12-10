namespace Catalog.Application.Products.GetProduct;

/// <summary>The half of the key a call site writes (§8.3), and the tag §8.4 invalidates by.</summary>
public static class ProductCacheKeys
{
    // The version is the cached shape's, so an entry an earlier release wrote is never read as this one's.
    public static string Key(Guid productId) => $"product:{productId}:v7";

    public static string Tag(Guid productId) => $"product:{productId}";
}

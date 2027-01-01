// Removed with: Catalog
using Web.Bff.ProductImages;

namespace Web.Bff.Tests;

public partial class BffFactory
{
    /// <summary>The store a client would be told to <c>PUT</c> to; <c>.invalid</c> never resolves.</summary>
    public const string StoreEndpoint = "https://store.invalid:9000";

    public const string StoreBucket = "product-images";

    static partial void AddStoreSettings(List<KeyValuePair<string, string?>> settings) =>
        settings.AddRange(
            [
                new($"{ObjectStoreOptions.SectionName}:Endpoint", StoreEndpoint),
                new($"{ObjectStoreOptions.SectionName}:Bucket", StoreBucket),
                new($"{ObjectStoreOptions.SectionName}:Region", "us-east-1"),
                new($"{ObjectStoreOptions.SectionName}:AccessKey", "not-a-real-key"),
                new($"{ObjectStoreOptions.SectionName}:SecretKey", "not-a-real-secret"),
                new($"{ObjectStoreOptions.SectionName}:PathStyle", "true")
            ]);
}

namespace Exchange.Application.Sales;

/// <summary>What the source calls the products an order names by the platform's own ids.</summary>
public interface ISoldProducts
{
    /// <returns>Those of <paramref name="productIds"/> that have an external identifier, by product.</returns>
    Task<IReadOnlyDictionary<Guid, string>> ExternalIdsAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken ct);
}

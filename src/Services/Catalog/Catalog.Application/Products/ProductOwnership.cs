using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products;

/// <summary>
/// The resource-level check every write that loads a product takes (§11.4): ADR-074's ownership, or the
/// permission that overrides it on the operator's suspension (ADR-301).
/// </summary>
internal static class ProductOwnership
{
    /// <summary>
    /// True only for the seller who published it. A caller who is not is answered as for an unknown id, since a
    /// 403 would confirm the product exists; a product with no seller belongs to no caller.
    /// </summary>
    public static bool IsCallers(Product product, ICurrentUser currentUser) =>
        currentUser.TryGetId(out Guid caller) && product.Seller == new SellerId(caller);

    /// <summary>The caller's own product while it is not withdrawn, or the failure a write on it answers.</summary>
    public static Task<Result<Product>> WritableAsync(
        IProductRepository products,
        ICurrentUser currentUser,
        Guid productId,
        CancellationToken ct) =>
        LoadAsync(products, productId, product => IsCallers(product, currentUser), ct);

    /// <summary>
    /// Any seller's product while it is not withdrawn, for a caller holding <paramref name="permission"/>: the
    /// override is asked of the claim here as well as of the route's policy (§11.4, ADR-301).
    /// </summary>
    public static Task<Result<Product>> OverriddenAsync(
        IProductRepository products,
        ICurrentUser currentUser,
        string permission,
        Guid productId,
        CancellationToken ct) =>
        LoadAsync(products, productId, _ => currentUser.HasPermission(permission), ct);

    private static async Task<Result<Product>> LoadAsync(
        IProductRepository products,
        Guid productId,
        Func<Product, bool> mayWrite,
        CancellationToken ct)
    {
        Product? product = await products.GetAsync(new ProductId(productId), ct);
        if (product is null || !mayWrite(product))
            return Result.Failure<Product>(ProductErrors.NotFound);

        // A rule failure rather than the aggregate's guard, since the request was well-formed (§10.5).
        return product.WithdrawnAt is null ? Result.Success(product) : Result.Failure<Product>(ProductErrors.Withdrawn);
    }
}

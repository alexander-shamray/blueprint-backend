using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products;

/// <summary>ADR-074's resource-level check, shared by every write that loads a product (§11.4).</summary>
internal static class ProductOwnership
{
    /// <summary>
    /// True only for the seller who published it. A caller who is not is answered as for an unknown id, since a
    /// 403 would confirm the product exists; a product with no seller belongs to no caller.
    /// </summary>
    public static bool IsCallers(Product product, ICurrentUser currentUser) =>
        currentUser.TryGetId(out Guid caller) && product.Seller == new SellerId(caller);

    /// <summary>The caller's own product while it is not withdrawn, or the failure a write on it answers.</summary>
    public static async Task<Result<Product>> WritableAsync(
        IProductRepository products,
        ICurrentUser currentUser,
        Guid productId,
        CancellationToken ct)
    {
        Product? product = await products.GetAsync(new ProductId(productId), ct);
        if (product is null || !IsCallers(product, currentUser))
            return Result.Failure<Product>(ProductErrors.NotFound);

        // A rule failure rather than the aggregate's guard, since the request was well-formed (§10.5).
        return product.WithdrawnAt is null ? Result.Success(product) : Result.Failure<Product>(ProductErrors.Withdrawn);
    }
}

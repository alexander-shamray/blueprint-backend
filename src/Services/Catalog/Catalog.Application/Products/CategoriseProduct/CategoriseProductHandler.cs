using Catalog.Domain.Categories;
using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.CategoriseProduct;

/// <summary>Checks the caller owns the product (§11.4) and the category exists, and places it (ADR-297).</summary>
public sealed class CategoriseProductHandler(
    IProductRepository products,
    ICategoryRepository categories,
    ICurrentUser currentUser,
    TimeProvider clock) : ICommandHandler<CategoriseProductCommand, Result>
{
    public async Task<Result> HandleAsync(CategoriseProductCommand command, CancellationToken ct)
    {
        Result<Product> loaded = await ProductOwnership.WritableAsync(products, currentUser, command.ProductId, ct);
        if (loaded.IsFailure)
            return Result.Failure(loaded.Error);

        CategoryId? category = command.CategoryId is { } id ? new CategoryId(id) : null;

        // A category is never removed, so one found here is still there at the commit.
        if (category is { } wanted && await categories.GetAsync(wanted, ct) is null)
            return Result.Failure(ProductErrors.CategoryNotFound);

        loaded.Value.Categorise(category, clock.GetUtcNow());

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}

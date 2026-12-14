using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.SetTaxCategory;

/// <summary>Loads, checks the caller owns the product (§11.4), and the aggregate takes the category (§5.4).</summary>
public sealed class SetTaxCategoryHandler(IProductRepository products, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<SetTaxCategoryCommand, Result>
{
    public async Task<Result> HandleAsync(SetTaxCategoryCommand command, CancellationToken ct)
    {
        Result<Product> loaded = await ProductOwnership.WritableAsync(products, currentUser, command.ProductId, ct);
        if (loaded.IsFailure)
            return Result.Failure(loaded.Error);

        Product product = loaded.Value;

        if (product is { Status: ProductStatus.Published, TaxCategory: { } named } && named != command.TaxCategory)
            return Result.Failure(ProductErrors.TaxCategoryFixed);

        // Non-null by the validator's NotNull, which runs before any handler (§6.3).
        product.SetTaxCategory(command.TaxCategory!, clock.GetUtcNow());

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}

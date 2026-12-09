using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.SetShelfLifeMargin;

/// <summary>Loads, checks the caller owns the product (§11.4), and lets the aggregate take the margin (§5.4).</summary>
public sealed class SetShelfLifeMarginHandler(IProductRepository products, ICurrentUser currentUser)
    : ICommandHandler<SetShelfLifeMarginCommand, Result>
{
    public async Task<Result> HandleAsync(SetShelfLifeMarginCommand command, CancellationToken ct)
    {
        Result<Product> loaded = await ProductOwnership.WritableAsync(products, currentUser, command.ProductId, ct);
        if (loaded.IsFailure)
            return Result.Failure(loaded.Error);

        Product product = loaded.Value;

        // Non-null by the validator's NotNull, which runs before any handler (§6.3).
        int days = command.Days!.Value;
        if (product.ShelfLifeDays is { } shelfLife && days >= shelfLife)
            return Result.Failure(ProductErrors.MarginNotShorterThanShelfLife);

        product.SetMinimumRemainingShelfLife(days);

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}

using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.SetShelfLifeMargin;

/// <summary>Loads, checks the caller owns the product (§11.4), and lets the aggregate take the margin (§5.4).</summary>
public sealed class SetShelfLifeMarginHandler(IProductRepository products, ICurrentUser currentUser)
    : ICommandHandler<SetShelfLifeMarginCommand, Result>
{
    public async Task<Result> HandleAsync(SetShelfLifeMarginCommand command, CancellationToken ct)
    {
        Product? product = await products.GetAsync(new ProductId(command.ProductId), ct);
        if (product is null || !ProductOwnership.IsCallers(product, currentUser))
            return Result.Failure(ProductErrors.NotFound);

        if (product.WithdrawnAt is not null)
            return Result.Failure(ProductErrors.Withdrawn);

        // Non-null by the validator's NotNull, which runs before any handler (§6.3).
        product.SetMinimumRemainingShelfLife(command.Days!.Value);

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}

using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.SetAttributes;

/// <summary>Loads, checks the caller owns the product (§11.4), and the aggregate takes the attributes (§5.4).</summary>
public sealed class SetAttributesHandler(IProductRepository products, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<SetAttributesCommand, Result>
{
    public async Task<Result> HandleAsync(SetAttributesCommand command, CancellationToken ct)
    {
        Result<Product> loaded = await ProductOwnership.WritableAsync(products, currentUser, command.ProductId, ct);
        if (loaded.IsFailure)
            return Result.Failure(loaded.Error);

        if (command.ShelfLifeDays is { } days && loaded.Value.MinimumRemainingShelfLifeDays >= days)
            return Result.Failure(ProductErrors.MarginNotShorterThanShelfLife);

        // The unit is non-null beside an amount by the validator, which runs before any handler (§6.3).
        NetContent? netContent = command.NetContentAmount is { } amount
            ? NetContent.Of(amount, command.NetContentUnit!)
            : null;

        loaded.Value.SetAttributes(
            command.Brand,
            command.Composition,
            netContent,
            command.ShelfLifeDays,
            clock.GetUtcNow());

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}

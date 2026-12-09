using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.ChangePrice;

/// <summary>
/// Loads, checks the caller owns the product (§11.4) and what the validator cannot see, and lets the aggregate
/// reprice (§5.4, §6.4).
/// </summary>
public sealed class ChangePriceHandler(IProductRepository products, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<ChangePriceCommand, Result>
{
    public async Task<Result> HandleAsync(ChangePriceCommand command, CancellationToken ct)
    {
        Result<Product> loaded = await ProductOwnership.WritableAsync(products, currentUser, command.ProductId, ct);
        if (loaded.IsFailure)
            return Result.Failure(loaded.Error);

        Product product = loaded.Value;

        if (product.IsBound)
            return Result.Failure(ProductErrors.OwnedBySource);

        // Non-null by the validator's NotNull, which runs before any handler (§6.3).
        var price = Money.Of(command.Amount!.Value, command.Currency);

        // A rule failure rather than the aggregate's guard, since the request was well-formed (§10.5). A draft's
        // currency is fixed at its publication, not before (ADR-293).
        if (product.Status == ProductStatus.Published && price.Currency != product.Price!.Value.Currency)
            return Result.Failure(ProductErrors.CurrencyFixed);

        product.ChangePrice(price, clock.GetUtcNow());

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}

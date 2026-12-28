using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.WithdrawProduct;

/// <summary>Loads, checks the caller owns the product (§11.4), and lets the aggregate withdraw it (§5.4).</summary>
public sealed class WithdrawProductHandler(IProductRepository products, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<WithdrawProductCommand, Result>
{
    public async Task<Result> HandleAsync(WithdrawProductCommand command, CancellationToken ct)
    {
        // Before the load, as an identify does: a barcode it adds after the load would keep its seller on a withdrawn
        // product (ADR-283).
        await products.LockAsync(new ProductId(command.ProductId), ct);

        Result<Product> loaded = await ProductOwnership.WritableAsync(products, currentUser, command.ProductId, ct);
        if (loaded.IsFailure)
            return Result.Failure(loaded.Error);

        Product product = loaded.Value;

        product.Withdraw(clock.GetUtcNow());

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}

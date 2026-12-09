using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.DraftProduct;

/// <summary>Thin by §6.4's design: the seller is the principal, never a body field (§11.4).</summary>
public sealed class DraftProductHandler(IProductRepository products, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<DraftProductCommand, Result<Guid>>
{
    public Task<Result<Guid>> HandleAsync(DraftProductCommand command, CancellationToken ct)
    {
        if (!currentUser.TryGetId(out Guid seller))
            return Task.FromResult(Result.Failure<Guid>(ProductErrors.NoSeller));

        // Both or neither, by the validator, which runs before any handler (§6.3).
        Money? price = command.Amount is { } amount ? Money.Of(amount, command.Currency!) : null;
        var product = Product.Draft(command.Name, price, clock.GetUtcNow(), new SellerId(seller));

        products.Add(product);

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Task.FromResult(Result.Success(product.Id.Value));
    }
}

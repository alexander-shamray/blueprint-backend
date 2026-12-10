using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.SetText;

/// <summary>Loads, checks the caller owns the product (§11.4), and the aggregate takes the text (§5.4).</summary>
public sealed class SetTextHandler(IProductRepository products, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<SetTextCommand, Result>
{
    public async Task<Result> HandleAsync(SetTextCommand command, CancellationToken ct)
    {
        // Before the load, as the gallery's set takes it: a change of a localisation alone can touch only its own
        // rows, which the product's row version never checks (ADR-300, ADR-304).
        await products.LockAsync(new ProductId(command.ProductId), ct);

        Result<Product> loaded = await ProductOwnership.WritableAsync(products, currentUser, command.ProductId, ct);
        if (loaded.IsFailure)
            return Result.Failure(loaded.Error);

        // Non-null by the validator, which runs before any handler (§6.3).
        loaded.Value.SetText(
            command.Name,
            command.Description,
            [.. command.Localisations!.Select(l => new ProductLocalisation(l.Locale, l.Name, l.Description))],
            clock.GetUtcNow());

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}

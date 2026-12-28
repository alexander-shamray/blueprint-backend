using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.PublishDraft;

/// <summary>Loads, checks the caller owns a draft with a price (§11.4), and lets the aggregate publish it.</summary>
public sealed class PublishDraftHandler(IProductRepository products, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<PublishDraftCommand, Result>
{
    public async Task<Result> HandleAsync(PublishDraftCommand command, CancellationToken ct)
    {
        // Before the load, as an identify does: its barcodes can change with the draft's row version unchecked, and the
        // publication would announce the set it loaded (ADR-283).
        await products.LockAsync(new ProductId(command.ProductId), ct);

        Result<Product> loaded = await ProductOwnership.WritableAsync(products, currentUser, command.ProductId, ct);
        if (loaded.IsFailure)
            return Result.Failure(loaded.Error);

        Product product = loaded.Value;

        // Rule failures rather than the aggregate's guards, since the request was well-formed (§10.5).
        if (product.Status == ProductStatus.Published)
            return Result.Failure(ProductErrors.AlreadyPublished);
        if (product.Price is null)
            return Result.Failure(ProductErrors.PriceMissing);
        if (product.Seller is { } seller &&
            await products.CountListedAsync(seller, ct) >= Product.MaxListedPerSeller)
        {
            return Result.Failure(ProductErrors.ListingFull);
        }

        product.PublishDraft(clock.GetUtcNow());

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}

using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.IdentifyProduct;

/// <summary>
/// Loads, checks the caller owns the product (§11.4), that no external system does (ADR-283) and what the validator
/// cannot see, and lets the aggregate take the identifiers (§5.4, §6.4).
/// </summary>
public sealed class IdentifyProductHandler(IProductRepository products, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<IdentifyProductCommand, Result>
{
    public async Task<Result> HandleAsync(IdentifyProductCommand command, CancellationToken ct)
    {
        Result<Product> loaded = await ProductOwnership.WritableAsync(products, currentUser, command.ProductId, ct);
        if (loaded.IsFailure)
            return Result.Failure(loaded.Error);

        Product product = loaded.Value;

        if (product.IsBound)
            return Result.Failure(ProductErrors.OwnedBySource);

        if (command.ExternalId is not null && product.SuspendedBySource)
            return Result.Failure(ProductErrors.SourceSuspended);

        // Both non-null: the ownership check above matched a seller, and the validator requires the set (§6.3).
        SellerId seller = product.Seller!.Value;
        IReadOnlyList<string> barcodes = command.Barcodes!;

        if (command.ExternalId is { } externalId && await products.IsExternalIdTakenAsync(seller, externalId, ct))
            return Result.Failure(ProductErrors.ExternalIdTaken);

        if (await products.FindTakenBarcodeAsync(seller, product.Id, barcodes, ct) is { } taken)
            return Result.Failure(ProductErrors.BarcodeTaken(taken));

        product.Identify(command.ExternalId, command.AccountingName, barcodes, clock.GetUtcNow());

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}

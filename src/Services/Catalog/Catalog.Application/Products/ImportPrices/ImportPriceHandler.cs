using Catalog.Application.Products.Imports;
using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.ImportPrices;

/// <summary>Reprices the seller's product with the external identifier, a draft or a suspended one too.</summary>
public sealed class ImportPriceHandler(IProductRepository products, TimeProvider clock)
    : ICommandHandler<ImportPriceCommand, Result<ImportedProduct>>
{
    public async Task<Result<ImportedProduct>> HandleAsync(ImportPriceCommand command, CancellationToken ct)
    {
        PriceRecord record = command.Record;

        // Non-null by the call's validator (§6.3).
        decimal amount = record.Amount!.Value;

        if (!IdentifierRules.IsExternalId(record.ExternalId))
            return Result.Failure<ImportedProduct>(ProductErrors.ExternalIdInvalid);
        if (!PriceRules.IsCurrency(record.Currency))
            return Result.Failure<ImportedProduct>(ProductErrors.CurrencyInvalid);
        if (!PriceRules.IsAmount(amount, record.Currency))
            return Result.Failure<ImportedProduct>(ProductErrors.AmountInvalid);

        // Held, as a product import holds it.
        var seller = new SellerId(command.SellerId);
        if (await products.HoldByExternalIdAsync(seller, record.ExternalId, ct) is not { } product)
            return Result.Failure<ImportedProduct>(ProductErrors.NotFound);
        if (product.WithdrawnAt is not null)
            return Result.Failure<ImportedProduct>(ProductErrors.Withdrawn);

        var price = Money.Of(amount, record.Currency);
        if (price == product.Price)
            return Result.Success(ImportedProduct.Of(ImportOutcome.Unchanged, product));
        if (product.Status == ProductStatus.Published && price.Currency != product.Price!.Value.Currency)
            return Result.Failure<ImportedProduct>(ProductErrors.CurrencyFixed);

        product.ChangePrice(price, clock.GetUtcNow());

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success(ImportedProduct.Of(ImportOutcome.Updated, product));
    }
}

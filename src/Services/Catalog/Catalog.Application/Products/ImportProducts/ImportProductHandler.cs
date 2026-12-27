using Catalog.Application.Products.Imports;
using Catalog.Domain.Products;
using Common.Application;
using Common.Domain;

namespace Catalog.Application.Products.ImportProducts;

/// <summary>
/// Finds the seller's product by its external identifier and sets the members its source owns, or drafts one a
/// person publishes later (ADR-362).
/// </summary>
public sealed class ImportProductHandler(IProductRepository products, TimeProvider clock)
    : ICommandHandler<ImportProductCommand, Result<ImportedProduct>>
{
    public async Task<Result<ImportedProduct>> HandleAsync(ImportProductCommand command, CancellationToken ct)
    {
        ProductRecord record = command.Record;
        if (!IdentifierRules.IsExternalId(record.ExternalId))
            return Result.Failure<ImportedProduct>(ProductErrors.ExternalIdInvalid);

        var seller = new SellerId(command.SellerId);

        // Held, so a hand edit of the product waits rather than failing the call on its row version.
        Product? product = await products.HoldByExternalIdAsync(seller, record.ExternalId, ct);

        return record.Deleted == true ? Delete(product) : await SetAsync(seller, product, record, ct);
    }

    // The record's other members are not read, so nothing wrong with one keeps a deleted product on sale.
    private Result<ImportedProduct> Delete(Product? product)
    {
        if (product is null)
            return Result.Success(new ImportedProduct(ImportOutcome.Unchanged, null, null));
        if (product.WithdrawnAt is not null || product.SuspendedBySource)
            return Result.Success(ImportedProduct.Of(ImportOutcome.Unchanged, product));

        product.SetSuspended(SuspensionSide.Source, true, clock.GetUtcNow());

        return Result.Success(ImportedProduct.Of(ImportOutcome.Updated, product));
    }

    private async Task<Result<ImportedProduct>> SetAsync(
        SellerId seller,
        Product? product,
        ProductRecord record,
        CancellationToken ct)
    {
        // Non-null by the call's validator, for a record that is not a deletion.
        string accountingName = record.AccountingName!;
        string unit = record.Unit!;
        IReadOnlyList<string> barcodes = record.Barcodes!;
        bool suspended = !record.ForSale!.Value;

        if (!IdentifierRules.IsAccountingName(accountingName))
            return Result.Failure<ImportedProduct>(ProductErrors.AccountingNameInvalid);
        if (!IdentifierRules.AreBarcodes(barcodes))
            return Result.Failure<ImportedProduct>(ProductErrors.BarcodesInvalid);
        if (UnitsOfMeasure.DecimalPlacesOf(unit) is null)
            return Result.Failure<ImportedProduct>(ProductErrors.UnitUnlisted);
        if (product?.WithdrawnAt is not null)
            return Result.Failure<ImportedProduct>(ProductErrors.Withdrawn);
        if (product is not null && record.IsHeld(product))
            return Result.Success(ImportedProduct.Of(ImportOutcome.Unchanged, product));
        if (product is { Status: ProductStatus.Published } && product.Unit != unit)
            return Result.Failure<ImportedProduct>(ProductErrors.UnitFixed);
        if (product is null && await products.CountDraftsAsync(seller, ct) >= Product.MaxDraftsPerSeller)
            return Result.Failure<ImportedProduct>(ProductErrors.DraftsFull);

        DateTimeOffset now = clock.GetUtcNow();
        ImportOutcome outcome = product is null ? ImportOutcome.Created : ImportOutcome.Updated;

        // The name starts as the source's and is the platform's from then on (ADR-283).
        product ??= Product.Draft(accountingName, null, now, seller);

        if (await products.FindTakenBarcodeAsync(seller, product.Id, barcodes, ct) is { } taken)
            return Result.Failure<ImportedProduct>(ProductErrors.BarcodeTaken(taken));

        if (product.Unit != unit)
            product.MeasureIn(unit);
        product.Identify(record.ExternalId, accountingName, barcodes, now);
        product.SetSuspended(SuspensionSide.Source, suspended, now);

        if (outcome == ImportOutcome.Created)
            products.Add(product);

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success(ImportedProduct.Of(outcome, product));
    }
}

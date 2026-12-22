using Catalog.Domain.Products;

namespace Catalog.Application.Products.Imports;

/// <summary>What one record's own transaction did, a refusal being the command's failure instead.</summary>
public sealed record ImportedProduct(ImportOutcome Outcome, Guid? ProductId, int? MinimumRemainingShelfLifeDays)
{
    internal static ImportedProduct Of(ImportOutcome outcome, Product product) =>
        new(outcome, product.Id.Value, product.MinimumRemainingShelfLifeDays);
}

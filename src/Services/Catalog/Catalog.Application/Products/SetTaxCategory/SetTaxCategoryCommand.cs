using Common.Application;

namespace Catalog.Application.Products.SetTaxCategory;

/// <summary>Name the category one of the caller's own products is taxed in (ADR-340).</summary>
/// <remarks>The platform's own member, so a bound product's is named by hand too (ADR-283).</remarks>
public sealed record SetTaxCategoryCommand(
    Guid CommandId,
    Guid ProductId,
    // Nullable, so an omitted category is the validator's 400; a product is never put back to having none.
    string? TaxCategory) : ICommand<Result>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.product.set-tax-category";
}

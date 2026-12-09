using Common.Application;

namespace Catalog.Application.Products.IdentifyProduct;

/// <summary>Set what an external system knows one of the caller's own products by, each member whole.</summary>
/// <remarks>
/// An <c>ExternalId</c> binds the product, after which its source owns every member here (ADR-283). Keyed rather
/// than convergent: a stale repeat would put an older set of barcodes back (ADR-058).
/// </remarks>
public sealed record IdentifyProductCommand(
    Guid CommandId,
    Guid ProductId,
    string? ExternalId,
    string? AccountingName,
    // Nullable, so an omitted set is the validator's 400 rather than one that clears the product's.
    IReadOnlyList<string>? Barcodes) : ICommand<Result>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.product.identify";
}

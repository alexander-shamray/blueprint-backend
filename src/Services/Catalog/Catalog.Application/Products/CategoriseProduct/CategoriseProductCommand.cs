using Common.Application;

namespace Catalog.Application.Products.CategoriseProduct;

/// <summary>Place one of the caller's own products in a category, or in none where it is null (ADR-297).</summary>
/// <remarks>
/// Keyed rather than convergent, as the attributes are: a stale repeat would put an older category back (ADR-058).
/// The platform's own member, so a bound product's too.
/// </remarks>
public sealed record CategoriseProductCommand(Guid CommandId, Guid ProductId, Guid? CategoryId)
    : ICommand<Result>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.product.categorise";
}

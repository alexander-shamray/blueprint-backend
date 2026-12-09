using Common.Application;

namespace Catalog.Application.Products.SetShelfLifeMargin;

/// <summary>Set how many whole days before its expiry a batch of the product stops being sold.</summary>
/// <remarks>The platform's own member, so a bound product's is set by hand too (ADR-283).</remarks>
public sealed record SetShelfLifeMarginCommand(
    Guid CommandId,
    Guid ProductId,
    // Nullable, so an omitted number is the validator's 400 rather than a bound 0 and no margin.
    int? Days) : ICommand<Result>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.product.set-shelf-life-margin";
}

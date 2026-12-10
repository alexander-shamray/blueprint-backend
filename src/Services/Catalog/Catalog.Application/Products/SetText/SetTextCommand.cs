using Catalog.Application.Products.PublishProduct;
using Common.Application;

namespace Catalog.Application.Products.SetText;

/// <summary>Set the name, description and localisations of a caller's own product, each whole (ADR-304).</summary>
/// <remarks>
/// A null description clears it, and the localisations replace those held, so a caller starts from the own read.
/// Keyed rather than convergent, as the attributes are: a stale repeat would put an older text back (ADR-058).
/// </remarks>
public sealed record SetTextCommand(
    Guid CommandId,
    Guid ProductId,
    string Name,
    string? Description,
    // Nullable, so an omitted list is a 400 rather than every localisation removed.
    IReadOnlyList<LocalisationInput>? Localisations) : ICommand<Result>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.product.set-text";
}

using Common.Application;

namespace Catalog.Application.Products.SetAttributes;

/// <summary>Set the card's attributes of one of the caller's own products, each member whole (ADR-295).</summary>
/// <remarks>
/// A null member clears it, so a caller starts from the own read. Keyed rather than convergent, as identifiers are:
/// a stale repeat would put an older set back (ADR-058). The platform's own members, so a bound product's too.
/// </remarks>
public sealed record SetAttributesCommand(
    Guid CommandId,
    Guid ProductId,
    string? Brand,
    string? Composition,
    // Both or neither, in one of NetContent's units.
    decimal? NetContentAmount,
    string? NetContentUnit,
    int? ShelfLifeDays) : ICommand<Result>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.product.set-attributes";
}

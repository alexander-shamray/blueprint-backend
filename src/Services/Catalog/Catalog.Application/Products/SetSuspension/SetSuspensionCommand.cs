using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.SetSuspension;

/// <summary>Set or lift one side's suspension of a product, the operator's of any seller's (ADR-301).</summary>
/// <remarks>
/// The side is the route's, so neither side's request can name the other's flag (ADR-293). Keyed rather than
/// declared retry-safe, since a repeat after another write would undo it (§8.5).
/// </remarks>
public sealed record SetSuspensionCommand(Guid CommandId, Guid ProductId, SuspensionSide Side, bool? Suspended)
    : ICommand<Result>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.product.suspension";
}

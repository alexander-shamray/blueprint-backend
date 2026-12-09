using Common.Application;

namespace Catalog.Application.Products.SetGallery;

/// <summary>Set the gallery of one of the caller's own products whole, in the order given (ADR-300).</summary>
/// <remarks>
/// Each entry is a key: an upload's, which is attached as the thumbnail's is (§10.8), or one the gallery already
/// holds, which keeps that image. Keyed rather than convergent, as identifiers are (ADR-058).
/// </remarks>
public sealed record SetGalleryCommand(
    Guid CommandId,
    Guid ProductId,
    // Nullable, so an omitted gallery is the validator's 400 rather than one that clears the product's.
    IReadOnlyList<string>? ImageKeys) : ICommand<Result>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.product.set-gallery";
}

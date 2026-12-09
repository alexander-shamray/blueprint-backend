using Common.Application;

namespace Catalog.Application.Products.DraftProduct;

/// <summary>Start a product its seller publishes later, with or without a price yet (ADR-293).</summary>
/// <remarks>
/// The rest of a product is set on the draft by the writes that set it on a published one, the identifiers and
/// the margin; <c>PublishProductCommand</c> stays the one-step path, with an image, text and barcodes (ADR-293).
/// </remarks>
public sealed record DraftProductCommand(Guid CommandId, string Name, decimal? Amount = null, string? Currency = null)
    : ICommand<Result<Guid>>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.product.draft";
}

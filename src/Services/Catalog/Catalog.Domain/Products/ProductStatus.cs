namespace Catalog.Domain.Products;

/// <summary>Whether a product is on sale yet; its withdrawal is a column of its own, which a draft may have.</summary>
/// <remarks>No member is zero, so EF Core never reads one as unset and leaves the column's default (ADR-292).</remarks>
public enum ProductStatus
{
    /// <summary>Seen only by its seller's writers: in no public read and no event.</summary>
    Draft = 1,

    Published = 2
}

namespace Catalog.Domain.Products;

/// <summary>Whether a person has published the product; its withdrawal is a column of its own, as a draft's.</summary>
/// <remarks>No member is zero, so EF Core never reads one as unset and leaves the column's default (ADR-292).</remarks>
public enum ProductStatus
{
    /// <summary>Seen only by its seller's writers: in no public read and no event.</summary>
    Draft = 1,

    Published = 2
}

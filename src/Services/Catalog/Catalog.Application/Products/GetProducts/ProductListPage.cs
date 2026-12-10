namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// The listing's page: <see cref="Common.Application.CursorPage{T}"/>'s two members, and the query a searched page
/// answered in place of <c>q</c> where it corrected one, null where it answered <c>q</c> as typed or had none
/// (ADR-312).
/// </summary>
public sealed record ProductListPage(
    IReadOnlyList<ProductSummaryDto> Items,
    string? NextCursor,
    string? CorrectedQuery);

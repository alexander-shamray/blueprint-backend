using Common.Application;

namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// The catalogue listing, cursor-paginated as §6.5 and ADR-016 require, narrowed by <c>q</c> as ADR-306 decides and
/// ordered by <c>sort</c> as ADR-073 does, and narrowed to a category and the categories under it by <c>category</c>
/// (ADR-298); its page names the query it answered where it corrected <c>q</c> (ADR-312).
/// </summary>
public sealed record GetProductsQuery(
    string? Cursor,
    int Limit,
    string? Q = null,
    string? Sort = null,
    Guid? Category = null) : IQuery<ProductListPage>
{
    /// <summary>The text searched for, trimmed, and null where a blank <c>q</c> asks for no search.</summary>
    public string? Search => string.IsNullOrWhiteSpace(Q) ? null : Q.Trim();

    /// <summary>The ordering asked for (<see cref="ProductSort.Resolve"/>).</summary>
    public string Ordering => ProductSort.Resolve(Sort);
}

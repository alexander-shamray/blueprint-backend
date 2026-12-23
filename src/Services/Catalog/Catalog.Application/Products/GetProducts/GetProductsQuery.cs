using Common.Application;

namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// The catalogue listing, cursor-paginated (§6.5, ADR-016), narrowed by <c>q</c> (ADR-306) and <c>category</c>
/// (ADR-298), ordered by <c>sort</c> (ADR-073), and each row named in <c>locale</c> where it can be (ADR-377); its
/// page names the query it answered where it corrected <c>q</c> (ADR-312).
/// </summary>
public sealed record GetProductsQuery(
    string? Cursor,
    int Limit,
    string? Q = null,
    string? Sort = null,
    Guid? Category = null,
    string? Locale = null) : IQuery<ProductListPage>
{
    /// <summary>The text searched for, trimmed, and null where a blank <c>q</c> asks for no search.</summary>
    public string? Search => string.IsNullOrWhiteSpace(Q) ? null : Q.Trim();

    /// <summary>The ordering asked for (<see cref="ProductSort.Resolve"/>).</summary>
    public string Ordering => ProductSort.Resolve(Sort);
}

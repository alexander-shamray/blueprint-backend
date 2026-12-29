namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// A listed product the search matched, with its listing keys: the name and instant a searched page is ordered by
/// and the category it is narrowed by, so the page is cut in memory and its statement reads only its rows (ADR-309).
/// </summary>
public sealed record ProductMatch(Guid Id, string Name, DateTimeOffset PublishedAt, Guid? CategoryId)
{
    // A searched page's orderings, run in memory and each tied on the id as the statements' are (ADR-309); the name's
    // ignores case ordinally, so every replica orders alike whatever its culture data, and a cursor reads alike on all.
    private static readonly Comparer<ProductMatch> NewestFirst = Comparer<ProductMatch>.Create(
        (x, y) => y.PublishedAt.CompareTo(x.PublishedAt) is var at and not 0 ? at : y.Id.CompareTo(x.Id));

    private static readonly Comparer<ProductMatch> ByName = Comparer<ProductMatch>.Create(
        (x, y) => StringComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name) is var name and not 0
            ? name
            : x.Id.CompareTo(y.Id));

    /// <summary>
    /// The first <paramref name="size"/> matches after <paramref name="after"/> in the page's ordering: one pass and
    /// a partial sort over the matches, however many a common word finds, and only these go to SQL Server (ADR-309).
    /// </summary>
    internal static List<ProductMatch> Batch(
        IEnumerable<ProductMatch> matches,
        string sort,
        ProductMatch? after,
        int size)
    {
        Comparer<ProductMatch> order = sort == ProductSort.Name ? ByName : NewestFirst;
        return [.. matches.Where(m => after is null || order.Compare(m, after) > 0).Order(order).Take(size)];
    }
}

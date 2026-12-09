using System.Globalization;
using Common.Application;

namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// The listing's opaque cursor (ADR-016): the ordering, the search and the category it was minted under, then the
/// last row's sort key and its <c>Id</c> tiebreaker, so a cursor reused under another query is refused rather than
/// read as a position in an ordering it does not belong to (ADR-073, ADR-298).
/// </summary>
public sealed record ProductCursor(
    string Sort,
    string? Search,
    Guid? Category,
    DateTimeOffset? PublishedAt,
    string? Name,
    Guid Id)
{
    public static ProductCursor ForNewest(string? search, Guid? category, DateTimeOffset publishedAt, Guid id) =>
        new(ProductSort.Newest, search, category, publishedAt.ToUniversalTime(), null, id);

    public static ProductCursor ForName(string? search, Guid? category, string name, Guid id) =>
        new(ProductSort.Name, search, category, null, name, id);

    public bool Matches(string sort, string? search, Guid? category) =>
        string.Equals(Sort, sort, StringComparison.Ordinal)
        && string.Equals(Search, search, StringComparison.Ordinal)
        && Category == category;

    public string Encode()
    {
        string search = Search ?? "";
        string category = Category is { } id ? id.ToString("N") : "";
        string key = PublishedAt is { } at ? at.UtcTicks.ToString(CultureInfo.InvariantCulture) : Name!;

        // Both free-text fields may hold the separator, so the search is length-prefixed and the key is the rest.
        return Cursor.Wrap(
            string.Create(CultureInfo.InvariantCulture, $"{Sort}:{Id:N}:{category}:{search.Length}:{search}{key}"));
    }

    /// <summary>Null for null and for anything unreadable, so an edited cursor gets the first page (§6.5).</summary>
    /// <remarks>A cursor minted before the category has a field fewer, and so is unreadable (ADR-298).</remarks>
    public static ProductCursor? Decode(string? cursor)
    {
        string[]? parts = Cursor.Unwrap(cursor)?.Split(':', 5);
        if (parts is not { Length: 5 } ||
            !Guid.TryParseExact(parts[1], "N", out Guid id) ||
            !TryReadCategory(parts[2], out Guid? category) ||
            !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int length) ||
            length > parts[4].Length)
        {
            return null;
        }

        string? search = length == 0 ? null : parts[4][..length];
        string key = parts[4][length..];

        return parts[0] switch
        {
            ProductSort.Newest when ReadInstant(key) is { } at =>
                new ProductCursor(parts[0], search, category, at, null, id),
            ProductSort.Name when key.Length > 0 => new ProductCursor(parts[0], search, category, null, key, id),
            _ => null
        };
    }

    private static bool TryReadCategory(string field, out Guid? category)
    {
        category = null;
        if (field.Length == 0)
            return true;
        if (!Guid.TryParseExact(field, "N", out Guid id))
            return false;

        category = id;
        return true;
    }

    private static DateTimeOffset? ReadInstant(string key) =>
        long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) &&
        ticks <= DateTime.MaxValue.Ticks
            ? new DateTimeOffset(ticks, TimeSpan.Zero)
            : null;
}

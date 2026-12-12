using Common.Application;

namespace Ordering.Application.Orders.Packing.FindPackingProducts;

/// <summary>The search's opaque cursor (ADR-016): the last row's name and its <c>ProductId</c> tiebreaker.</summary>
/// <remarks>It carries no query: every search pages in one order, so its place holds under any (ADR-274).</remarks>
internal static class PackingProductCursor
{
    public static string Encode(string name, Guid productId) => Cursor.Wrap($"{productId:N}:{name}");

    /// <summary>Null for null and for anything unreadable, so an edited cursor gets the first page (§6.5).</summary>
    public static (string Name, Guid ProductId)? Decode(string? cursor) =>
        Cursor.Unwrap(cursor)?.Split(':', 2) is [{ } id, { Length: > 0 } name] &&
        Guid.TryParseExact(id, "N", out Guid productId)
            ? (name, productId)
            : null;
}

using System.Text.Json;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Carts;

/// <summary>The one form a cart's lists are stored in, which the write side and the view both read (ADR-349).</summary>
internal static class CartJson
{
    private sealed record StoredLine(Guid ProductId, decimal Quantity);

    private sealed record StoredDifference(Guid ProductId, decimal? Shared, decimal? Returned);

    internal static string Write(IReadOnlyList<CartLine> lines) =>
        JsonSerializer.Serialize(lines.Select(l => new StoredLine(l.Product.Value, l.Quantity)));

    internal static IReadOnlyList<CartLine> ReadLines(string json) =>
        [.. JsonSerializer.Deserialize<StoredLine[]>(json)!
            .Select(l => new CartLine(new ProductId(l.ProductId), l.Quantity))];

    internal static string Write(IReadOnlyList<CartDifference> differences) =>
        JsonSerializer.Serialize(
            differences.Select(d => new StoredDifference(d.Product.Value, d.Shared, d.Returned)));

    internal static IReadOnlyList<CartDifference> ReadDifferences(string json) =>
        [.. JsonSerializer.Deserialize<StoredDifference[]>(json)!
            .Select(d => new CartDifference(new ProductId(d.ProductId), d.Shared, d.Returned))];

    internal static string Write(IReadOnlyList<string> codes) => JsonSerializer.Serialize(codes);

    internal static IReadOnlyList<string> ReadCodes(string json) => JsonSerializer.Deserialize<string[]>(json)!;
}

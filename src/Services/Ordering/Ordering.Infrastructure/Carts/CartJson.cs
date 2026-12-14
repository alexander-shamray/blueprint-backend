using System.Text.Json;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Carts;

/// <summary>The one form a cart's lists are stored in, which the write side and the view both read (ADR-349).</summary>
internal static class CartJson
{
    private sealed record StoredLine(Guid ProductId, decimal Quantity);

    internal static string Write(IReadOnlyList<CartLine> lines) =>
        JsonSerializer.Serialize(lines.Select(l => new StoredLine(l.Product.Value, l.Quantity)));

    internal static IReadOnlyList<CartLine> ReadLines(string json) =>
        [.. JsonSerializer.Deserialize<StoredLine[]>(json)!
            .Select(l => new CartLine(new ProductId(l.ProductId), l.Quantity))];

    internal static string Write(IReadOnlyList<string> codes) => JsonSerializer.Serialize(codes);

    internal static IReadOnlyList<string> ReadCodes(string json) => JsonSerializer.Deserialize<string[]>(json)!;
}

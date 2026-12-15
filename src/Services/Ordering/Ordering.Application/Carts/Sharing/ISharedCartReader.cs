using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.Sharing;

/// <summary>Shared and returned carts as they are stored, for the two views (§6.5).</summary>
public interface ISharedCartReader
{
    Task<SharedCartContents?> GetAsync(SharedCartKey key, CancellationToken ct);

    /// <summary>The latest returned first, less those with nothing left to settle.</summary>
    Task<IReadOnlyList<ReturnedCartContents>> ReturnedToAsync(CustomerId sender, int atMost, CancellationToken ct);
}

public sealed record SharedCartContents(
    CustomerId Sender,
    string Currency,
    IReadOnlyList<CartLine> Lines,
    DateTimeOffset ExpiresAt);

public sealed record ReturnedCartContents(
    Guid Id,
    DateTimeOffset ReturnedAt,
    IReadOnlyList<NamedDifference> Differences);

/// <param name="ProductName">Null where no event that names it has reached Ordering.</param>
public sealed record NamedDifference(CartDifference Difference, string? ProductName, string Unit);

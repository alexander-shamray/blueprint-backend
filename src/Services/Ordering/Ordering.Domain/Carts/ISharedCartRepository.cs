using Ordering.Domain.Orders;

namespace Ordering.Domain.Carts;

/// <summary>Shared carts, to make, adopt or end; a reader of one reads its own way (§6.5).</summary>
public interface ISharedCartRepository
{
    /// <summary>Holds the row until the unit ends, so its sender's erasure waits for a copy being returned to them
    /// and then deletes that too.</summary>
    Task<SharedCart?> GetAsync(SharedCartKey key, CancellationToken ct);

    /// <summary>Every one the customer has shared, the expired included.</summary>
    Task<IReadOnlyList<SharedCart>> OfAsync(CustomerId sender, CancellationToken ct);

    void Add(SharedCart cart);

    void Remove(SharedCart cart);
}

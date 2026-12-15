using Ordering.Domain.Orders;

namespace Ordering.Domain.Carts;

/// <summary>Returned copies, to change; the sender's list reads its own way (§6.5).</summary>
public interface IReturnedCartRepository
{
    /// <summary>Null for one returned to somebody else, as for none.</summary>
    Task<ReturnedCart?> GetAsync(Guid id, CustomerId sender, CancellationToken ct);

    Task<ReturnedCart?> GetAsync(SharedCartKey shared, CustomerId recipient, CancellationToken ct);

    void Add(ReturnedCart cart);
}

using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Packing;

/// <summary>§11.4's resource-level check on an order being packed: the caller holds its claim (ADR-330).</summary>
public static class PackingClaim
{
    /// <summary>Null when the caller holds the order, and otherwise why they may not touch it.</summary>
    public static Error? Refuse(
        Order order,
        ICurrentUser currentUser,
        DateTimeOffset now,
        OrderFulfilmentOptions fulfilment) =>
        order.PackerAt(now, fulfilment.ClaimTimeout) switch
        {
            null => OrderErrors.NotClaimed,
            { } holder when currentUser.TryGetId(out Guid caller) && holder.Value == caller => null,
            _ => OrderErrors.ClaimedByAnother
        };
}

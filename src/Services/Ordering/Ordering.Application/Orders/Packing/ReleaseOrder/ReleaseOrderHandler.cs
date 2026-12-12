using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Packing.ReleaseOrder;

/// <summary>Gives up a claim the caller holds, and never another packer's (ADR-330).</summary>
public sealed class ReleaseOrderHandler(
    IOrderRepository orders,
    ICurrentUser currentUser,
    TimeProvider clock,
    OrderFulfilmentOptions fulfilment)
    : ICommandHandler<ReleaseOrderCommand, Result>
{
    public async Task<Result> HandleAsync(ReleaseOrderCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        if (PackingClaim.Refuse(order, currentUser, clock.GetUtcNow(), fulfilment) == OrderErrors.ClaimedByAnother)
            return Result.Failure(OrderErrors.ClaimedByAnother);

        order.ReleasePacking();

        return Result.Success();
    }
}

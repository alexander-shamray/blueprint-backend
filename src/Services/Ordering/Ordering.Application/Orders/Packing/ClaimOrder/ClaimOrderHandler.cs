using Common.Application;
using Common.Domain;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Packing.ClaimOrder;

/// <summary>The claim a packer takes; <see cref="Order.StartPacking"/> owns its rules (ADR-330).</summary>
public sealed class ClaimOrderHandler(
    IOrderRepository orders,
    ICurrentUser currentUser,
    TimeProvider clock,
    OrderFulfilmentOptions fulfilment)
    : ICommandHandler<ClaimOrderCommand, Result>
{
    public async Task<Result> HandleAsync(ClaimOrderCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        // Two who race are settled by the order's row version, the second getting §10.5's 409.
        try
        {
            order.StartPacking(new PackerId(currentUser.Id), clock.GetUtcNow(), fulfilment.ClaimTimeout);
        }
        catch (DomainException)
        {
            return Result.Failure(
                order.Status is OrderStatus.Confirmed ? OrderErrors.ClaimedByAnother : OrderErrors.NotClaimable);
        }

        return Result.Success();
    }
}

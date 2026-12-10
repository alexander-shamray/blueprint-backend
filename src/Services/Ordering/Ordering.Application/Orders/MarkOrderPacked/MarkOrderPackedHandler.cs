using Common.Application;
using Common.Domain;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.MarkOrderPacked;

/// <summary>The transition a packer asks for; <see cref="Order.MarkPacked"/> owns it (ADR-314).</summary>
public sealed class MarkOrderPackedHandler(IOrderRepository orders, TimeProvider clock)
    : ICommandHandler<MarkOrderPackedCommand, Result>
{
    public async Task<Result> HandleAsync(MarkOrderPackedCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        // MarkOrderShippedHandler's split: the confirmation is in flight, and §9.8's backoff waits for it.
        if (order.Status is OrderStatus.AwaitingStock or OrderStatus.AwaitingPayment)
            return Result.Failure(OrderErrors.NotConfirmed);

        try
        {
            order.MarkPacked(clock.GetUtcNow());
        }
        catch (DomainException)
        {
            // Cancelled: no retry changes it.
            return Result.Failure(OrderErrors.NotPackable);
        }

        return Result.Success();
    }
}

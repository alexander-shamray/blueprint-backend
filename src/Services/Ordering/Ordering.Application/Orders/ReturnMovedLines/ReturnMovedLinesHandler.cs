using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.ReturnMovedLines;

/// <summary>Puts the lines back on an order still being packed; <see cref="Order"/> owns which (ADR-381).</summary>
public sealed class ReturnMovedLinesHandler(IOrderRepository orders, TimeProvider clock)
    : ICommandHandler<ReturnMovedLinesCommand, Result>
{
    public async Task<Result> HandleAsync(ReturnMovedLinesCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        // Packed or cancelled since: its content is final, and an order never returns to Confirmed.
        if (order.Status is not OrderStatus.Confirmed)
            return Result.Failure(OrderErrors.NotAmendable);

        order.ReturnMoved(
            command.Revision,
            [
                .. command.Lines.Select(l => (
                    new ProductId(l.ProductId),
                    new LocationId(l.Asked),
                    new LocationId(l.HeldAt)))
            ],
            clock.GetUtcNow());

        return Result.Success();
    }
}

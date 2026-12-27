using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.RecordCapture;

/// <summary>Records on the order that its money was taken; <see cref="Order"/> owns what that changes.</summary>
public sealed class RecordCaptureHandler(IOrderRepository orders) : ICommandHandler<RecordCaptureCommand, Result>
{
    public async Task<Result> HandleAsync(RecordCaptureCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        order.RecordCapture(command.Sequence, command.Kept);

        return Result.Success();
    }
}

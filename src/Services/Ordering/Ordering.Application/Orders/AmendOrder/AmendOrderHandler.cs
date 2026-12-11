using Common.Application;
using Common.Domain;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.AmendOrder;

/// <summary>The amendment a packer asks for; <see cref="Order.Amend"/> owns every rule of it (ADR-319).</summary>
public sealed class AmendOrderHandler(IOrderRepository orders, TimeProvider clock)
    : ICommandHandler<AmendOrderCommand, Result>
{
    public async Task<Result> HandleAsync(AmendOrderCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        // MarkOrderPackedHandler's split: the confirmation is in flight, and §9.8's backoff waits for it.
        if (order.Status is OrderStatus.AwaitingStock or OrderStatus.AwaitingPayment)
            return Result.Failure(OrderErrors.NotConfirmed);

        try
        {
            order.Amend(
                command.AmendmentId,
                [.. command.Lines.Select(l => (new OrderLineId(l.LineId), l.Quantity))],
                clock.GetUtcNow());
        }
        catch (DomainException)
        {
            // Neither changes on a retry: the order left Confirmed, or the amendment breaks a rule of it.
            return Result.Failure(
                order.Status is OrderStatus.Confirmed ? OrderErrors.AmendmentRefused : OrderErrors.NotAmendable);
        }

        return Result.Success();
    }
}

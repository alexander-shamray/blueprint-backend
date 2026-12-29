using Common.Application;
using Common.Domain;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.CancelUnfilledOrder;

/// <summary>The picking service's word that nothing was found; <see cref="Order.CancelUnfilled"/> owns the transition
/// (ADR-394).</summary>
public sealed class CancelUnfilledOrderHandler(IOrderRepository orders, TimeProvider clock)
    : ICommandHandler<CancelUnfilledOrderCommand, Result>
{
    public async Task<Result> HandleAsync(CancelUnfilledOrderCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        // AmendOrderHandler's split: the confirmation is in flight, and §9.8's backoff waits for it.
        if (order.Status is OrderStatus.AwaitingStock or OrderStatus.AwaitingPayment)
            return Result.Failure(OrderErrors.NotConfirmed);

        if (order.PendingProposal is not null)
            return Result.Failure(OrderErrors.ProposalOpen);

        // Only a confirmed order can have moved on: a cancelled one still answers a repeat as done (ADR-394, ADR-433).
        if (order.Status is OrderStatus.Confirmed && command.Revision is { } followed && followed != order.Revision)
            return Result.Failure(OrderErrors.MovedOn);

        try
        {
            order.CancelUnfilled(clock.GetUtcNow());
        }
        catch (DomainException)
        {
            return Result.Failure(OrderErrors.NotUnfilled);
        }

        return Result.Success();
    }
}

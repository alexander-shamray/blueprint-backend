using Common.Application;
using Common.Domain;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Application.Orders.Packing;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.MarkOrderPacked;

/// <summary>The transition a packer asks for; <see cref="Order.MarkPacked"/> owns it (ADR-314).</summary>
public sealed class MarkOrderPackedHandler(
    IOrderRepository orders,
    ICurrentUser currentUser,
    TimeProvider clock,
    OrderFulfilmentOptions fulfilment)
    : ICommandHandler<MarkOrderPackedCommand, Result>
{
    public async Task<Result> HandleAsync(MarkOrderPackedCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        // MarkOrderShippedHandler's split: the confirmation is in flight, and §9.8's backoff waits for it.
        bool fromQueue = command.InitiatedBy is CommandOrigin.System;
        if (fromQueue && order.Status is OrderStatus.AwaitingStock or OrderStatus.AwaitingPayment)
            return Result.Failure(OrderErrors.NotConfirmed);

        // On a confirmed order alone: the packing drops the claim, so a repeat holds none and changes nothing.
        DateTimeOffset now = clock.GetUtcNow();
        if (!fromQueue
            && order.Status is OrderStatus.Confirmed
            && PackingClaim.Refuse(order, currentUser, now, fulfilment) is { } refusal)
        {
            return Result.Failure(refusal);
        }

        // The answer may change the content this would make final (ADR-335).
        if (order.PendingProposal is not null)
            return Result.Failure(OrderErrors.ProposalOpen);

        try
        {
            order.MarkPacked(now);
        }
        catch (DomainException)
        {
            // Cancelled, or asked for over HTTP before it was confirmed: no retry is owed.
            return Result.Failure(OrderErrors.NotPackable);
        }

        return Result.Success();
    }
}

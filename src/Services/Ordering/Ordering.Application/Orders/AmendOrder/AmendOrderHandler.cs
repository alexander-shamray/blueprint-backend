using Common.Application;
using Common.Domain;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Application.Orders.Packing;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.AmendOrder;

/// <summary>The amendment a packer asks for; <see cref="Order.Amend"/> owns every rule of it (ADR-319).</summary>
public sealed class AmendOrderHandler(
    IOrderRepository orders,
    ICurrentUser currentUser,
    TimeProvider clock,
    OrderFulfilmentOptions fulfilment)
    : ICommandHandler<AmendOrderCommand, Result>
{
    public async Task<Result> HandleAsync(AmendOrderCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        // A repeat is answered before the claim is asked for, since the first may have been the claim's last act.
        if (order.Amendments.Contains(command.AmendmentId))
            return Result.Success();

        // MarkOrderPackedHandler's split: the confirmation is in flight, and §9.8's backoff waits for it.
        bool fromQueue = command.InitiatedBy is CommandOrigin.System;
        if (fromQueue && order.Status is OrderStatus.AwaitingStock or OrderStatus.AwaitingPayment)
            return Result.Failure(OrderErrors.NotConfirmed);

        DateTimeOffset now = clock.GetUtcNow();
        if (!fromQueue
            && order.Status is OrderStatus.Confirmed
            && PackingClaim.Refuse(order, currentUser, now, fulfilment) is { } refusal)
        {
            return Result.Failure(refusal);
        }

        try
        {
            order.Amend(
                command.AmendmentId,
                [.. command.Lines.Select(l => (new OrderLineId(l.LineId), Stated(l)))],
                now);

            // The packer is still at work, so the claim runs on from here (ADR-330).
            if (!fromQueue)
                order.StartPacking(new PackerId(currentUser.Id), now, fulfilment.ClaimTimeout);
        }
        catch (DomainException e)
        {
            // Neither changes on a retry: the order left Confirmed, or the amendment breaks a rule of it.
            return Result.Failure(
                order.Status is OrderStatus.Confirmed
                    ? OrderErrors.AmendmentRefused(e.Message)
                    : OrderErrors.NotAmendable);
        }

        return Result.Success();
    }

    private static decimal Stated(AmendedQuantity line) =>
        line.Quantity ??
        throw new InvalidOperationException(
            "AmendOrderCommand reached the handler with a line of no quantity; the validator refuses that (§6.4).");
}

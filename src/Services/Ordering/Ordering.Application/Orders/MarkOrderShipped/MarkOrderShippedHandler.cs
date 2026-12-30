using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Microsoft.Extensions.Logging;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.MarkOrderShipped;

/// <summary>The transition §9.6's saga asks for on <c>ShipmentDispatched</c>.</summary>
public sealed class MarkOrderShippedHandler(
    IOrderRepository orders,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<MarkOrderShippedHandler> log)
    : ICommandHandler<MarkOrderShippedCommand, Result>
{
    public async Task<Result> HandleAsync(MarkOrderShippedCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        // ConfirmOrderHandler's split one state later: the confirmation is in flight, and §9.8's backoff waits.
        if (order.Status is OrderStatus.AwaitingStock or OrderStatus.AwaitingPayment)
            return Result.Failure(OrderErrors.NotConfirmed);

        // The parcel has left an order nobody wants, which only this order knows once its saga has ended (ADR-437).
        // A success, since a failure would roll the review back (§6.3).
        if (order.Status is OrderStatus.Cancelled)
        {
            await OrderReviews.RaiseAsync(
                unitOfWork,
                clock,
                log,
                command.OrderId,
                ReviewReasons.CancelledAfterConfirmation,
                ct);

            return Result.Success();
        }

        try
        {
            DateTimeOffset now = clock.GetUtcNow();

            // A despatch is Shipping's fact, so it proves the packing of an order confirmed before the step existed,
            // whose shipment was booked on confirmation (ADR-314).
            if (order.Status is OrderStatus.Confirmed)
            {
                // What left is what the order holds, so there is nothing more to ask its customer (ADR-335).
                if (order.PendingProposal is { } proposal)
                    order.WithdrawProposal(proposal.Id, now);

                order.MarkPacked(now);
            }

            order.MarkShipped(command.Tracking, now);
        }
        catch (DomainException)
        {
            // Shipped or Delivered: no retry changes either.
            return Result.Failure(OrderErrors.NotShippable);
        }

        return Result.Success();
    }
}

using Common.Application;
using Common.Domain;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Packing.SetLineBatches;

/// <summary>The batches a packer took a line from; <see cref="Order.SetBatches"/> owns their rules (ADR-359).</summary>
public sealed class SetLineBatchesHandler(
    IOrderRepository orders,
    ICurrentUser currentUser,
    TimeProvider clock,
    OrderFulfilmentOptions fulfilment)
    : ICommandHandler<SetLineBatchesCommand, Result>
{
    public async Task<Result> HandleAsync(SetLineBatchesCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);
        if (order.Status is not OrderStatus.Confirmed)
            return Result.Failure(OrderErrors.NotPackable);

        DateTimeOffset now = clock.GetUtcNow();
        if (PackingClaim.Refuse(order, currentUser, now, fulfilment) is { } refusal)
            return Result.Failure(refusal);

        OrderLineId line = new(command.LineId);
        if (order.Lines.All(l => l.Id != line))
            return Result.Failure(OrderErrors.LineNotFound);

        try
        {
            order.SetBatches(line, [.. command.Batches.Select(b => new LineBatch(b.Code, Stated(b.Quantity)))]);
        }
        catch (DomainException e)
        {
            return Result.Failure(OrderErrors.BatchesRefused(e.Message));
        }

        // The claim runs on (ADR-330), and writing it moves the order's row version, which a line's own column does
        // not: the packing or an amendment made at once is then the later one's 409.
        order.StartPacking(new PackerId(currentUser.Id), now, fulfilment.ClaimTimeout);

        return Result.Success();
    }

    private static decimal Stated(decimal? quantity) =>
        quantity ??
        throw new InvalidOperationException(
            "SetLineBatchesCommand reached the handler with a batch of no quantity; the validator refuses it (§6.4).");
}

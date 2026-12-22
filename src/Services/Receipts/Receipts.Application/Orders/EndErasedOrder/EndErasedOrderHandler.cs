using Common.Application;
using Receipts.Application.Privacy;

namespace Receipts.Application.Orders.EndErasedOrder;

/// <summary>Anonymises the one order, as the erasure would have had its packing arrived before it.</summary>
/// <remarks>Scoped to the order, since the subject may have placed others after the erasure (ADR-099).</remarks>
public sealed class EndErasedOrderHandler(IReceiptsPersonalDataStore store)
    : ICommandHandler<EndErasedOrderCommand, Result>
{
    public async Task<Result> HandleAsync(EndErasedOrderCommand command, CancellationToken ct)
    {
        await store.AnonymiseOrderAsync(command.OrderId, command.CustomerId, ct);

        return Result.Success();
    }
}

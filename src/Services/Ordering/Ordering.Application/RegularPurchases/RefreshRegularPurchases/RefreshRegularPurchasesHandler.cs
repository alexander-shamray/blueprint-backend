using Common.Application;
using Ordering.Application.Privacy;
using Ordering.Domain.Orders;

namespace Ordering.Application.RegularPurchases.RefreshRegularPurchases;

public sealed class RefreshRegularPurchasesHandler(
    IRegularPurchaseStore store,
    RegularPurchaseProfiler profiler,
    IPersonalDataErasureRepository erasures)
    : ICommandHandler<RefreshRegularPurchasesCommand, Result>
{
    public async Task<Result> HandleAsync(RefreshRegularPurchasesCommand command, CancellationToken ct)
    {
        // From the order and not the event, whose copy of the id outlives an erasure (§9.4).
        if (await store.CustomerOfAsync(new OrderId(command.OrderId), ct) is not { } customer)
            return Result.Success();

        // An erasure that took the lock first leaves only the orders it spared to derive from (ADR-137, ADR-099).
        await erasures.LockSubjectAsync(customer.Value, ct);
        await profiler.RefreshAsync(customer, ct);

        return Result.Success();
    }
}

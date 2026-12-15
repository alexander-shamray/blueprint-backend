using Common.Application;
using Ordering.Application.Privacy;
using Ordering.Domain.Orders;

namespace Ordering.Application.RegularPurchases.SetRegularPurchaseSettings;

/// <summary>Switching off erases the profile in the same unit; switching on derives it again (ADR-353).</summary>
public sealed class SetRegularPurchaseSettingsHandler(
    IRegularPurchaseStore store,
    RegularPurchaseProfiler profiler,
    IPersonalDataErasureRepository erasures,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<SetRegularPurchaseSettingsCommand, Result>
{
    public async Task<Result> HandleAsync(SetRegularPurchaseSettingsCommand command, CancellationToken ct)
    {
        CustomerId customer = new(currentUser.Id);
        await erasures.LockSubjectAsync(customer.Value, ct);   // ADR-137

        if (command.Recorded is true)
        {
            await store.SwitchOnAsync(customer, ct);
            await profiler.RefreshAsync(customer, ct);

            return Result.Success();
        }

        DateTimeOffset now = clock.GetUtcNow();
        await store.SwitchOffAsync(customer, await erasures.RequestsErasingAsync(customer.Value, now, ct), now, ct);
        await store.ReplaceAsync(customer, [], ct);

        return Result.Success();
    }
}

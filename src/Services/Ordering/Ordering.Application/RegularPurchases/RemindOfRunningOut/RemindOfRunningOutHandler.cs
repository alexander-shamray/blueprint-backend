using Common.Application;
using Ordering.Application.Privacy;
using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;

namespace Ordering.Application.RegularPurchases.RemindOfRunningOut;

/// <summary>Judges the profile as it is under the lock, so a second replica's pass, or an order since, finds nothing
/// left to raise (ADR-364).</summary>
public sealed class RemindOfRunningOutHandler(
    IRunningOutReminderRepository reminders,
    IRegularPurchaseReader profiles,
    IPersonalDataErasureRepository erasures,
    RegularPurchaseOptions options,
    TimeProvider clock)
    : ICommandHandler<RemindOfRunningOutCommand, Result>
{
    public async Task<Result> HandleAsync(RemindOfRunningOutCommand command, CancellationToken ct)
    {
        CustomerId customer = new(command.CustomerId);
        await erasures.LockSubjectAsync(customer.Value, ct);   // ADR-137

        if (await reminders.GetAsync(customer, ct) is not { } reminder)
            return Result.Success();

        RegularPurchase[] purchases = [.. (await profiles.GetAsync(customer, ct)).Products.Select(p => p.Purchase)];

        // The window deleted the profile, or a replica of the release before did and knew no reminder.
        if (purchases.Length == 0)
        {
            reminders.Remove(reminder);
            return Result.Success();
        }

        DateTimeOffset now = clock.GetUtcNow();
        reminder.Remind(
            purchases,
            options.RunningOutAhead,
            await erasures.RequestsErasingAsync(customer.Value, now, ct),
            now);

        return Result.Success();
    }
}

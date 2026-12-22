using Ordering.Domain.Orders;

namespace Ordering.Domain.RegularPurchases;

/// <summary>§5.6's repository for the reminders; each call is made under the customer's lock (ADR-137).</summary>
public interface IRunningOutReminderRepository
{
    Task<RunningOutReminder?> GetAsync(CustomerId customer, CancellationToken ct);

    void Add(RunningOutReminder reminder);

    void Remove(RunningOutReminder reminder);
}

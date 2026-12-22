using Microsoft.EntityFrameworkCore;
using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.RegularPurchases;

internal sealed class RunningOutReminderRepository(OrderingDbContext db) : IRunningOutReminderRepository
{
    public Task<RunningOutReminder?> GetAsync(CustomerId customer, CancellationToken ct) =>
        db.RunningOutReminders.SingleOrDefaultAsync(r => r.Id == customer, ct);

    public void Add(RunningOutReminder reminder) => db.Add(reminder);

    public void Remove(RunningOutReminder reminder) => db.Remove(reminder);
}

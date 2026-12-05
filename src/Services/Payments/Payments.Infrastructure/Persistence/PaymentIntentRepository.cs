using Microsoft.EntityFrameworkCore;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Infrastructure.Persistence;

/// <summary>A plain read: the handler's lock on the order's record serialises every write for the order.</summary>
internal sealed class PaymentIntentRepository(PaymentsDbContext db) : IPaymentIntentRepository
{
    public Task<PaymentIntent?> GetAsync(OrderId id, CancellationToken ct) =>
        db.PaymentIntents.SingleOrDefaultAsync(i => i.Id == id, ct);

    // Projected, so nothing is tracked before the lock: the handler reads the intent again once it holds it.
    public async Task<OrderId?> FindOrderAsync(string channel, string reference, CancellationToken ct)
    {
        List<OrderId> found = await db.PaymentIntents
            .AsNoTracking()
            // The column is binary (ADR-245), and `=` pads trailing spaces under every collation, so lengths too.
            .Where(i =>
                i.Channel == channel &&
                i.Reference == reference &&
                EF.Functions.DataLength(i.Reference) == EF.Functions.DataLength(reference))
            .Select(i => i.Id)
            .Take(2)
            .ToListAsync(ct);

        // A reference two intents hold names neither.
        return found.Count == 1 ? found[0] : null;
    }

    public void Add(PaymentIntent intent) => db.Add(intent);
}

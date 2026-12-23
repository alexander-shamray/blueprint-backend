using Microsoft.EntityFrameworkCore;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Infrastructure.Persistence;

/// <summary>A plain read: the handler's lock on the order's record serialises every write for the order.</summary>
internal sealed class PaymentIntentRepository(PaymentsDbContext db) : IPaymentIntentRepository
{
    public Task<PaymentIntent?> GetAsync(PaymentIntentId id, CancellationToken ct) =>
        db.PaymentIntents.SingleOrDefaultAsync(i => i.Order == id.Order && i.Sequence == id.Sequence, ct);

    public async Task<IReadOnlyList<PaymentIntent>> ListAsync(OrderId order, CancellationToken ct) =>
        await db.PaymentIntents.Where(i => i.Order == order).OrderBy(i => i.Sequence).ToListAsync(ct);

    // Projected, so nothing is tracked before the lock: the handler reads the intent again once it holds it.
    public async Task<PaymentIntentId?> FindAsync(string channel, string reference, CancellationToken ct)
    {
        var found = await db.PaymentIntents
            .AsNoTracking()
            // The column is binary (ADR-245), and `=` pads trailing spaces under every collation, so lengths too.
            .Where(i =>
                i.Channel == channel &&
                i.Reference == reference &&
                EF.Functions.DataLength(i.Reference) == EF.Functions.DataLength(reference))
            .Select(i => new { i.Order, i.Sequence })
            .Take(2)
            .ToListAsync(ct);

        // A reference two intents hold names neither.
        return found.Count == 1 ? new PaymentIntentId(found[0].Order, found[0].Sequence) : null;
    }

    public void Add(PaymentIntent intent) => db.Add(intent);
}

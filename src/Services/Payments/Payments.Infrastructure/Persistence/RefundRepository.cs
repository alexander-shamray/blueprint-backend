using Microsoft.EntityFrameworkCore;
using Payments.Domain.Intents;
using Payments.Domain.Refunds;

namespace Payments.Infrastructure.Persistence;

/// <summary>No lock of its own: the handler's lock on the order's record serialises its refunds' writes.</summary>
internal sealed class RefundRepository(PaymentsDbContext db) : IRefundRepository
{
    public Task<Refund?> GetAsync(RefundId id, CancellationToken ct) =>
        db.Refunds.SingleOrDefaultAsync(r => r.Id == id, ct);

    // Tracked, and in the order they were asked for, so a settlement is saved and a read is stable.
    public async Task<IReadOnlyList<Refund>> ListAsync(PaymentIntentId payment, CancellationToken ct) =>
        await db.Refunds
            .Where(r => r.Order == payment.Order && r.Sequence == payment.Sequence)
            .OrderBy(r => r.RequestedAt)
            .ToListAsync(ct);

    public void Add(Refund refund) => db.Add(refund);
}

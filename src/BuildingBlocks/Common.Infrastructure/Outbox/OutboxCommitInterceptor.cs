using Common.Infrastructure.Switching;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Common.Infrastructure.Outbox;

/// <summary>Raises <see cref="OutboxSignal"/> once a save that staged an <see cref="OutboxMessage"/> is durable
/// (ADR-228).</summary>
public sealed class OutboxCommitInterceptor(OutboxSignal signal) : CommitWakeInterceptor(signal)
{
    // A staged row is Added by the publisher's own Add, which no scan has to find.
    protected override bool LeavesWork(ChangeTracker tracker) =>
        tracker.Entries<OutboxMessage>().Any(e => e.State == EntityState.Added);
}

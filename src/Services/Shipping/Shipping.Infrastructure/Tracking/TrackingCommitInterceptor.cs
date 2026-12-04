using Common.Infrastructure.Switching;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Shipping.Domain.Shipments;

namespace Shipping.Infrastructure.Tracking;

/// <summary>Raises <see cref="TrackingSignal"/> once a save that gave a shipment its first poll is durable
/// (ADR-233).</summary>
/// <remarks>Only the first: a booking schedules it for the instant it commits, and every later one is the poll
/// interval away, which is the tick's to find (ADR-054).</remarks>
public sealed class TrackingCommitInterceptor(TrackingSignal signal) : CommitWakeInterceptor(signal)
{
    protected override bool LeavesWork(ChangeTracker tracker)
    {
        foreach (EntityEntry<Shipment> entry in tracker.Entries<Shipment>())
        {
            // Its own detection, since a booking is a property set that no Add announced.
            entry.DetectChanges();

            if (entry.State == EntityState.Modified &&
                entry.Property(s => s.NextPollAt) is { IsModified: true, OriginalValue: null, CurrentValue: not null })
            {
                return true;
            }
        }

        return false;
    }
}

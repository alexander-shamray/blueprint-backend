using Common.Infrastructure.Switching;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Shipping.Domain.Shipments;

namespace Shipping.Infrastructure.Fulfilment;

/// <summary>Raises <see cref="FulfilmentSignal"/> once a save that put a shipment in
/// <see cref="FulfilmentClaims.Claimable"/> is durable (ADR-233).</summary>
/// <remarks>A recorded shipment and a cancellation asked of a booked one, the two writes that hand the worker a
/// row due at once. The worker's backoff is raw SQL this never sees, so a failed row raises nothing
/// (ADR-052).</remarks>
public sealed class FulfilmentCommitInterceptor(FulfilmentSignal signal) : CommitWakeInterceptor(signal)
{
    protected override bool LeavesWork(ChangeTracker tracker)
    {
        foreach (EntityEntry<Shipment> entry in tracker.Entries<Shipment>())
        {
            if (entry.State == EntityState.Added && entry.Entity.Status == ShipmentStatus.Pending)
                return true;

            // Its own detection, since a move is a property set that no Add announced.
            entry.DetectChanges();

            if (entry.State == EntityState.Modified &&
                entry.Entity is { Status: ShipmentStatus.Booked, CancellationRefusedAt: null } &&
                entry.Property(s => s.CancellationRequestedAt) is { IsModified: true, CurrentValue: not null })
            {
                return true;
            }
        }

        return false;
    }
}

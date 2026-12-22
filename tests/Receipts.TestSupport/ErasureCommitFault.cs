using Common.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Receipts.TestSupport;

/// <summary>The commit of an erasure failing once, on demand, after its statements ran.</summary>
/// <remarks>Thrown inside the unit's transaction, so the audit row is gone only if it rolls back (§6.3).</remarks>
public sealed class ErasureCommitFault : SaveChangesInterceptor
{
    private int _armed;
    private DbContext? _taken;

    /// <summary>Whether a save reached the fault and was failed by it.</summary>
    public bool Fired { get; private set; }

    public void Arm()
    {
        Fired = false;
        _taken = null;
        Volatile.Write(ref _armed, 1);
    }

    public void Disarm() => Volatile.Write(ref _armed, 0);

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        bool erases = eventData.Context is not null &&
            eventData.Context.ChangeTracker.Entries<PersonalDataErasure>().Any(e => e.State == EntityState.Added);

        if (erases && Interlocked.Exchange(ref _armed, 0) == 1)
            _taken = eventData.Context;

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        if (_taken is null || !ReferenceEquals(_taken, eventData.Context))
            return base.SavedChangesAsync(eventData, result, cancellationToken);

        _taken = null;
        Fired = true;

        // Transient to SQL Server's execution strategy and to §9.8's policy alike, so the unit is retried whole.
        throw new TimeoutException("Injected commit fault.");
    }
}

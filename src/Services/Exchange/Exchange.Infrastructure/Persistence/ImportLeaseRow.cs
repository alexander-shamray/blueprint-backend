namespace Exchange.Infrastructure.Persistence;

/// <summary>The one row saying whose cycle runs. <see cref="ImportLease"/> alone reads and writes it, so the type
/// exists for the migration.</summary>
internal sealed class ImportLeaseRow
{
    public int Id { get; private set; }

    public Guid Holder { get; private set; }

    public DateTimeOffset LockedUntil { get; private set; }
}

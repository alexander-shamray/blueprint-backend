namespace Exchange.Infrastructure.Persistence;

/// <summary>One location's numbers, its turn to send and its backoff. <see cref="SqlSaleLanes"/> and
/// <see cref="Export.SaleTurns"/> alone write it, so the type exists for the migration.</summary>
internal sealed class SaleLaneRow
{
    public Guid LocationId { get; private set; }

    public string Code { get; private set; } = "";

    public long LastNumber { get; private set; }

    public long CountedThrough { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset NextAttemptAt { get; private set; }

    public DateTimeOffset? LockedUntil { get; private set; }

    public DateTimeOffset? FailingSince { get; private set; }
}

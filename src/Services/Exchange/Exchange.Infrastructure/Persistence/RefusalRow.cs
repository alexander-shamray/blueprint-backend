namespace Exchange.Infrastructure.Persistence;

/// <summary>One open refusal. <see cref="SqlImportJournal"/> alone writes it, so the type exists for the migration.
/// </summary>
internal sealed class RefusalRow
{
    public Guid Id { get; private set; }

    public string Flow { get; private set; } = "";

    public string Subject { get; private set; } = "";

    public string Batch { get; private set; } = "";

    public string Reason { get; private set; } = "";

    public string? Message { get; private set; }

    public DateTimeOffset FirstSeenAt { get; private set; }

    public DateTimeOffset LastSeenAt { get; private set; }

    public int SeenCount { get; private set; }
}

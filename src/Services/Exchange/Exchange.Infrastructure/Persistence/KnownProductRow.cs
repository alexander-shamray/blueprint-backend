namespace Exchange.Infrastructure.Persistence;

/// <summary>What an external identifier names, as Catalog last answered. <see cref="SqlImportJournal"/> alone writes
/// it, so the type exists for the migration.</summary>
internal sealed class KnownProductRow
{
    public string ExternalId { get; private set; } = "";

    public Guid ProductId { get; private set; }

    public int ShelfLifeMarginDays { get; private set; }
}

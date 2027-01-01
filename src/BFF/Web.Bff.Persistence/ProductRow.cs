// Removed with: Ordering
namespace Web.Bff.Persistence;

/// <summary>A product's name as Catalog published it, joined on read so a line never snapshots one (E.6.10).</summary>
public sealed class ProductRow
{
    public Guid ProductId { get; private set; }

    public string Name { get; private set; } = null!;

    /// <summary>The stamp of the newest event written here, a rename's included (ADR-305).</summary>
    public DateTimeOffset PublishedAt { get; private set; }
}

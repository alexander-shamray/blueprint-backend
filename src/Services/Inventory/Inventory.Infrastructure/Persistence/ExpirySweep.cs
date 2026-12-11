namespace Inventory.Infrastructure.Persistence;

/// <summary>
/// The one row saying how far the expiry sweep has written levels; the ledger's SQL alone reads and writes it, so the
/// type exists for the migration (ADR-328).
/// </summary>
internal sealed class ExpirySweep
{
    public int Id { get; private set; }

    /// <summary>
    /// Each batch at an enabled location whose sellable-until is at or before this has had its product's level written;
    /// a disabled location's is left to the enable.
    /// </summary>
    public DateTimeOffset SweptThrough { get; private set; }
}

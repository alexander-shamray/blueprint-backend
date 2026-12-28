using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;

namespace Inventory.Application.Reservations;

/// <param name="Lines">Each line with the location it was taken at; empty when any line was short.</param>
public sealed record LedgerOutcome(
    IReadOnlyList<ReservationLine> Lines,
    IReadOnlyList<ReservedLevel> Levels,
    IReadOnlyList<ProductId> Unavailable);

/// <param name="Lines">Each line as the move left it held.</param>
/// <param name="Shortfalls">Per short line, what it asked for beyond what its location had free.</param>
public sealed record MoveOutcome(
    IReadOnlyList<ReservationLine> Lines,
    IReadOnlyList<ReservationLine> Shortfalls,
    IReadOnlyList<ReservedLevel> Levels);

/// <param name="Levels">Each product's level, a batch of which at an enabled location stopped being sellable.</param>
/// <param name="Filled">Whether the sweep stopped at its bound, so more may have passed than it wrote.</param>
public sealed record SweepOutcome(IReadOnlyList<ReservedLevel> Levels, bool Filled);

/// <summary>One page of an external location's figures (ADR-332).</summary>
/// <param name="SnapshotId">The read a snapshot's page belongs to, stamped on its rows; absent for changes.</param>
/// <param name="End">Present on a read's final page alone.</param>
public sealed record ImportPage(
    LocationId Location,
    Guid? SnapshotId,
    IReadOnlyList<ImportedBatch> Batches,
    ImportEnd? End);

/// <summary>What a batch's row is set to.</summary>
public sealed record ImportedBatch(
    ProductId ProductId,
    string BatchCode,
    decimal OnHand,
    DateTimeOffset? Expiry,
    DateTimeOffset? SellableUntil);

/// <param name="Settled">The orders whose sale the read's figures count.</param>
/// <param name="AsOf">When the figures were read at their source.</param>
public sealed record ImportEnd(IReadOnlyList<OrderId> Settled, DateTimeOffset AsOf);

/// <param name="Source">Who counts the location, null when there is none; only an external one was written.</param>
/// <param name="Levels">Each product's level that moved, or that the location had never had a figure in.</param>
/// <param name="Shortfalls">Each product newly sold short of what the location has committed.</param>
public sealed record ImportOutcome(
    StockSource? Source,
    IReadOnlyList<ReservedLevel> Levels,
    IReadOnlyList<ProductId> Shortfalls);

/// <summary>
/// §7.3's statements, each under its product's <c>StockItems</c> row lock, taken in ProductId order; a location's hold
/// or flag write comes before any of them (ADR-321).
/// </summary>
public interface IStockLedger
{
    /// <summary>
    /// Takes a line naming a location there, and the rest at the first enabled location by rank that has every one of
    /// them in full, all under a savepoint rolled back to when any line is short (ADR-318).
    /// </summary>
    Task<LedgerOutcome> TryTakeAsync(IReadOnlyList<ReservationLine> lines, CancellationToken ct);

    /// <summary>Returns each held line to its location with no guard, and the levels after.</summary>
    Task<IReadOnlyList<ReservedLevel>> GiveBackAsync(IReadOnlyList<ReservationLine> lines, CancellationToken ct);

    /// <summary>
    /// Moves each held line to the quantity wanted: a decrease is given back with no guard, and an increase takes what
    /// is free, at most what it asks, enabled or not, since the goods are packed (ADR-320). A line wanted at another
    /// location goes there whole, as a reservation is taken, or stays where it is held (ADR-381).
    /// </summary>
    Task<MoveOutcome> MoveAsync(
        IReadOnlyList<ReservationLine> held,
        IReadOnlyList<ReservationLine> wanted,
        CancellationToken ct);

    /// <summary>
    /// Ends the commitment of each line at a local location and lowers on hand there by as much, earliest-expiring
    /// sellable batch first; a short commitment is a ledger fault, not a business outcome.
    /// </summary>
    /// <returns>The lines it settled: one at an external location waits for its import (ADR-332).</returns>
    Task<IReadOnlyList<ReservationLine>> FulfilAsync(IReadOnlyList<ReservationLine> lines, CancellationToken ct);

    /// <summary>
    /// Marks settled every fulfilled line at a location with nothing open, as its source changes, so that no import
    /// settles one a replica of the release before the mark fulfilled (ADR-332).
    /// </summary>
    Task CloseAsync(LocationId location, CancellationToken ct);

    /// <summary>Sets all the location holds of the product to one count with no batch, and the level after.</summary>
    /// <returns>Null, writing nothing, when the location would sell less than it has committed.</returns>
    Task<ReservedLevel?> SetOnHandAsync(LocationId location, ProductId product, decimal onHand, CancellationToken ct);

    /// <summary>
    /// Holds the location against a change of its flag or source until the transaction ends, and reads its source;
    /// taken before any product's lock, as every statement that may add a row at a location takes it (ADR-321).
    /// </summary>
    /// <returns>Null when there is no such location.</returns>
    Task<StockSource?> HoldAsync(LocationId location, CancellationToken ct);

    /// <summary>
    /// Sets whether the location counts, keeping it from every other writer until the transaction ends; taken before
    /// any product's lock, so no statement can add a row there meanwhile (ADR-321).
    /// </summary>
    /// <returns>What the flag was, or null when there is no such location.</returns>
    Task<bool?> SetEnabledAsync(LocationId location, bool enabled, CancellationToken ct);

    /// <summary>Writes the level of every product the location holds, after <see cref="SetEnabledAsync"/>.</summary>
    Task<IReadOnlyList<ReservedLevel>> RelevelAsync(LocationId location, CancellationToken ct);

    /// <summary>
    /// Writes each product's level whose batch at an enabled location passed its sellable-until since the last sweep,
    /// on the database's clock: up to <paramref name="limit"/> batches and all tied with the last (ADR-328).
    /// </summary>
    /// <returns>Null, writing nothing, when another transaction is sweeping.</returns>
    Task<SweepOutcome?> SweepExpiredAsync(int limit, CancellationToken ct);

    /// <summary>
    /// Sets each batch at an external location to what the page says, even below what is committed, and on a read's
    /// final page settles its orders there, zeroes what a snapshot did not name and confirms the figures (ADR-332).
    /// </summary>
    Task<ImportOutcome> ImportAsync(ImportPage page, CancellationToken ct);
}

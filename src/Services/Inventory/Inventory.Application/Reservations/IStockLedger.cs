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
    /// Moves each held line to the quantity wanted at its location: a decrease is given back with no guard, and an
    /// increase takes what is free there, at most what it asks, enabled or not, since the goods are packed (ADR-320).
    /// </summary>
    Task<MoveOutcome> MoveAsync(
        IReadOnlyList<ReservationLine> held,
        IReadOnlyList<ReservationLine> wanted,
        CancellationToken ct);

    /// <summary>
    /// Ends each held line's commitment and lowers on hand at its location by as much, earliest-expiring sellable
    /// batch first; a short commitment is a ledger fault, not a business outcome.
    /// </summary>
    Task FulfilAsync(IReadOnlyList<ReservationLine> lines, CancellationToken ct);

    /// <summary>Sets the count of stock with no batch at the location, and the level after.</summary>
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
    /// Writes the level of every product with a batch at an enabled location whose sellable-until instant has passed,
    /// on the database's clock, since the last sweep, at most <paramref name="limit"/> batches' worth (ADR-325).
    /// </summary>
    /// <returns>Null, writing nothing, when another transaction is sweeping.</returns>
    Task<SweepOutcome?> SweepExpiredAsync(int limit, CancellationToken ct);
}

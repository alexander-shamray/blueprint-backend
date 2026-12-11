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

/// <summary>§7.3's statements, each under its product's <c>StockItems</c> row lock, taken in ProductId order.</summary>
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
}

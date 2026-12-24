using Common.Application;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;

namespace Inventory.Application.Reservations.Amend;

/// <summary>§3.2's derivation for OrderAmended: a held reservation follows what was packed (ADR-320).</summary>
public sealed class AmendReservationHandler(
    IReservationRepository reservations,
    IStockLedger ledger,
    TimeProvider clock)
    : ICommandHandler<AmendReservationCommand, Result>
{
    public async Task<Result> HandleAsync(AmendReservationCommand command, CancellationToken ct)
    {
        Reservation? reservation = await reservations.GetForUpdateAsync(new OrderId(command.OrderId), ct);

        // Read under the lock, so it cannot precede the instant of a writer this one waited behind.
        DateTimeOffset now = clock.GetUtcNow();

        // Released, failed, fulfilled, never reserved or already past this revision: nothing is held to move.
        if (reservation is null || !reservation.Admits(command.Revision))
            return Result.Success();

        MoveOutcome outcome = await ledger.MoveAsync(
            reservation.Lines,
            reservation.Wanted(await KnownAsync(reservation, command.Lines, ct)),
            ct);
        reservation.Amend(command.Revision, outcome.Lines, outcome.Shortfalls, outcome.Levels, now, command.Lines);
        return Result.Success();
    }

    /// <summary>The lines with no location where they name one that does not exist, at which a take would add a stock
    /// row (ADR-381).</summary>
    private async Task<IReadOnlyList<ReservationLine>> KnownAsync(
        Reservation reservation,
        IReadOnlyList<ReservationLine> lines,
        CancellationToken ct)
    {
        HashSet<LocationId> unknown = [];
        foreach (LocationId location in lines
                     .Select(l => l.LocationId)
                     .OfType<LocationId>()
                     .Except(reservation.Lines.Select(l => l.LocationId).OfType<LocationId>())
                     .OrderBy(l => l.Value))
        {
            if (await ledger.HoldAsync(location, ct) is null)
                unknown.Add(location);
        }

        return
        [
            .. lines.Select(l => l.LocationId is { } at && unknown.Contains(at) ? l with { LocationId = null } : l)
        ];
    }
}

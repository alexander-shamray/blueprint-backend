using Common.Application;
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

        MoveOutcome outcome = await ledger.MoveAsync(reservation.Lines, reservation.Wanted(command.Lines), ct);
        reservation.Amend(command.Revision, outcome.Lines, outcome.Shortfalls, outcome.Levels, now);
        return Result.Success();
    }
}

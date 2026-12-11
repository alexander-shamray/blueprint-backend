using Common.Application;
using Inventory.Domain.Reservations;

namespace Inventory.Application.Reservations.Amend;

/// <param name="Lines">One line per product, at what was packed of it; the reservation knows where.</param>
public sealed record AmendReservationCommand(Guid OrderId, int Revision, IReadOnlyList<ReservationLine> Lines)
    : ICommand<Result>;

using Common.Application;
using Inventory.Domain.Reservations;

namespace Inventory.Application.Reservations.Amend;

/// <param name="Lines">One line per product, at what was packed of it, and where if the order says (ADR-358).</param>
public sealed record AmendReservationCommand(Guid OrderId, int Revision, IReadOnlyList<ReservationLine> Lines)
    : ICommand<Result>;

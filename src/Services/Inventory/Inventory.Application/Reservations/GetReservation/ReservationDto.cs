namespace Inventory.Application.Reservations.GetReservation;

public sealed record ReservationLineDto(Guid ProductId, decimal Quantity);

public sealed record ReservationDto(
    Guid OrderId,
    string Status,
    IReadOnlyList<ReservationLineDto> Lines,
    DateTimeOffset UpdatedAt);

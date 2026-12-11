using Inventory.Domain.Locations;
using Inventory.Domain.Stock;

namespace Inventory.Domain.Reservations;

/// <param name="LocationId">Where the line is held; absent on a line nothing has taken yet, and on a failed one.</param>
public sealed record ReservationLine(ProductId ProductId, decimal Quantity, LocationId? LocationId = null);

/// <summary>
/// What §7.3's statements leave for one product: its level and the instant stamped under its row's lock, which is the
/// level event's <c>OccurredAt</c>.
/// </summary>
public sealed record ReservedLevel(ProductId ProductId, decimal Available, DateTimeOffset UpdatedAt);

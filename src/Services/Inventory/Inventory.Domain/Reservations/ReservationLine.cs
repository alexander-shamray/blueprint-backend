using Inventory.Domain.Locations;
using Inventory.Domain.Stock;

namespace Inventory.Domain.Reservations;

/// <param name="LocationId">Where the line is held; absent on a line nothing has taken, a failed one too.</param>
/// <param name="Settled">
/// Whether its commitment ended with its sale: at a local location by fulfilment, at an external one by the import
/// whose figures count the sale (ADR-332). Nothing at the location moves for it again.
/// </param>
public sealed record ReservationLine(
    ProductId ProductId,
    decimal Quantity,
    LocationId? LocationId = null,
    bool Settled = false);

/// <summary>
/// What §7.3's statements leave for one product: its level and the instant stamped under its row's lock, which is the
/// level event's <c>OccurredAt</c>.
/// </summary>
/// <param name="LocationAvailable">The location's part of the level, nothing while it is disabled (ADR-332).</param>
public sealed record ReservedLevel(
    ProductId ProductId,
    decimal Available,
    LocationId LocationId,
    decimal LocationAvailable,
    DateTimeOffset UpdatedAt);

/// <summary>A line held where it was, since it could not be held where an amendment asked (ADR-380).</summary>
public sealed record UnmovedLine(ProductId ProductId, LocationId Asked, LocationId HeldAt);

/// <summary>What an amendment packed beyond what its line's location had free, by revision (ADR-320).</summary>
public sealed record ReservationShortfall(int Revision, ProductId ProductId, decimal Quantity);

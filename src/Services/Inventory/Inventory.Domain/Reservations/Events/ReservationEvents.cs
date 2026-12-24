using Common.Domain;
using Inventory.Domain.Stock;

namespace Inventory.Domain.Reservations.Events;

/// <param name="Lines">The reservation's lines, each at the location holding it (ADR-328).</param>
public sealed record StockReservedDomainEvent(
    OrderId OrderId,
    IReadOnlyList<ReservationLine> Lines,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record StockReservationFailedDomainEvent(
    OrderId OrderId,
    IReadOnlyList<ProductId> UnavailableProductIds,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A postcondition, not a state change (ADR-024): nothing is held for this order.</summary>
public sealed record StockReleasedDomainEvent(OrderId OrderId, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A despatch met a reservation already released, ADR-029's open case; Local lane only (§3.2).</summary>
public sealed record DespatchedUnreservedDomainEvent(OrderId OrderId, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>An amendment left a line short of what was packed; Local lane only, for its counter (ADR-320).</summary>
public sealed record AmendmentShortfallDomainEvent(OrderId OrderId, int Revision, DateTimeOffset OccurredAt)
    : IDomainEvent;

/// <summary>An amendment's lines the ledger could not hold where the order says they are (ADR-380).</summary>
public sealed record StockMoveFailedDomainEvent(
    OrderId OrderId,
    int Revision,
    IReadOnlyList<UnmovedLine> Lines,
    DateTimeOffset OccurredAt) : IDomainEvent;

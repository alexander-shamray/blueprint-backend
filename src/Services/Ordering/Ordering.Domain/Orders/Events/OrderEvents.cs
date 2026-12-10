using Common.Domain;
using Ordering.Domain.Common;

namespace Ordering.Domain.Orders.Events;

/// <summary>Immutable copy of a line as it stood when the event was raised.</summary>
/// <remarks><paramref name="Unit"/> last and defaulted: an outbox row older than it held a piece (ADR-311).</remarks>
public sealed record OrderLineSnapshot(
    OrderLineId LineId,
    ProductId ProductId,
    decimal Quantity,
    Money UnitPrice,
    string Unit = UnitsOfMeasure.Piece);

/// <remarks><paramref name="AuthorisationAmount"/> last and defaulted: an outbox row older than it was placed when
/// every bound was its quantity, so its amount is <paramref name="Total"/> (ADR-315).</remarks>
public sealed record OrderPlacedDomainEvent(
    OrderId OrderId,
    CustomerId CustomerId,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt,
    Money? AuthorisationAmount = null) : IDomainEvent;

public sealed record OrderConfirmedDomainEvent(
    OrderId OrderId,
    CustomerId CustomerId,
    PaymentReference Reference,
    Address ShippingAddress,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record OrderPackedDomainEvent(
    OrderId OrderId,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record OrderStockConfirmedDomainEvent(
    OrderId OrderId,
    Money Total,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record OrderShippedDomainEvent(
    OrderId OrderId,
    CustomerId CustomerId,
    TrackingNumber Tracking,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record OrderCancelledDomainEvent(
    OrderId OrderId,
    CustomerId CustomerId,
    CancellationReason Reason,
    CancellationOrigin Origin,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt) : IDomainEvent;

using Common.Domain;
using Ordering.Domain.Common;

namespace Ordering.Domain.Orders.Events;

/// <summary>Immutable copy of a line as it stood when the event was raised.</summary>
/// <remarks><paramref name="Unit"/> defaulted: an outbox row older than it held a piece (ADR-311).
/// <paramref name="OrderedQuantity"/> defaulted: a row older than it was never amended, so null reads as
/// <paramref name="Quantity"/> (ADR-319). <paramref name="Replaces"/> last and defaulted: no line of an older row
/// replaced another (ADR-334).</remarks>
public sealed record OrderLineSnapshot(
    OrderLineId LineId,
    ProductId ProductId,
    decimal Quantity,
    Money UnitPrice,
    string Unit = UnitsOfMeasure.Piece,
    decimal? OrderedQuantity = null,
    OrderLineId? Replaces = null);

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

/// <remarks><paramref name="Revision"/> last and defaulted: a row older than it was packed unamended (ADR-319).
/// </remarks>
public sealed record OrderPackedDomainEvent(
    OrderId OrderId,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt,
    int Revision = 0) : IDomainEvent;

public sealed record OrderAmendedDomainEvent(
    OrderId OrderId,
    int Revision,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A line as a proposal would leave it, beside what it holds now; zero for one not on the order yet.</summary>
public sealed record ProposedLineSnapshot(
    OrderLineId LineId,
    ProductId ProductId,
    string Unit,
    decimal CurrentQuantity,
    decimal Quantity,
    Money UnitPrice,
    OrderLineId? Replaces = null);

/// <param name="Total">What the order would come to, not what it comes to now.</param>
public sealed record OrderAmendmentProposedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    Money Total,
    Money HeldAmount,
    IReadOnlyList<ProposedLineSnapshot> Lines,
    DateTimeOffset ExpiresAt,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <remarks>The <see cref="OrderAmendedDomainEvent"/> of the same unit of work carries the lines (ADR-335).</remarks>
public sealed record OrderAmendmentAcceptedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    Money Total,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <param name="Outcome">Any final state but <see cref="ProposalState.Accepted"/>.</param>
public sealed record OrderAmendmentClosedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    ProposalState Outcome,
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

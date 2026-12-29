using Common.Domain;
using Ordering.Domain.Common;

namespace Ordering.Domain.Orders.Events;

/// <summary>Immutable copy of a line as it stood when the event was raised.</summary>
/// <remarks>Each default is what an older outbox row means: <paramref name="Unit"/> a piece (ADR-311),
/// <paramref name="OrderedQuantity"/> <paramref name="Quantity"/>, never amended (ADR-319),
/// <paramref name="Replaces"/> no line (ADR-334), and the members after it nothing said (ADR-337, ADR-339, ADR-358,
/// ADR-359).</remarks>
public sealed record OrderLineSnapshot(
    OrderLineId LineId,
    ProductId ProductId,
    decimal Quantity,
    Money UnitPrice,
    string Unit = UnitsOfMeasure.Piece,
    decimal? OrderedQuantity = null,
    OrderLineId? Replaces = null,
    string? ProductName = null,
    LineTax? Tax = null,
    Money? Discount = null,
    LocationId? Location = null,
    IReadOnlyList<LineBatch>? Batches = null);

/// <summary>What a line or a charge bears, as it stood when the event was raised (ADR-337).</summary>
public sealed record LineTax(string? Category, decimal Rate, Money Amount);

/// <summary>Immutable copy of a charge, which nothing changes once the order is placed (ADR-339).</summary>
/// <param name="Kind">A <see cref="ChargeKind"/>'s value.</param>
public sealed record OrderChargeSnapshot(string Kind, Money Amount, Money Discount, LineTax Tax);

/// <remarks><paramref name="AuthorisationAmount"/> defaulted: an outbox row older than it was placed when
/// every bound was its quantity, so its amount is <paramref name="Total"/> (ADR-315). <paramref name="Breakdown"/>
/// and <paramref name="Charges"/> are last and defaulted on each event that has them: an older row says none (ADR-337,
/// ADR-339). So are the hold's two times, which an order held to no time has none of, and
/// <paramref name="PaymentChannel"/>, null where the customer named none.</remarks>
public sealed record OrderPlacedDomainEvent(
    OrderId OrderId,
    CustomerId CustomerId,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt,
    Money? AuthorisationAmount = null,
    OrderBreakdown? Breakdown = null,
    IReadOnlyList<OrderChargeSnapshot>? Charges = null,
    DateTimeOffset? PriceHeldUntil = null,
    DateTimeOffset? PriceLimit = null,
    string? PaymentChannel = null) : IDomainEvent;

/// <param name="PriceHeld">Whether the order's price was held to a time; false on an older row.</param>
public sealed record OrderConfirmedDomainEvent(
    OrderId OrderId,
    CustomerId CustomerId,
    PaymentReference Reference,
    Address ShippingAddress,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt,
    OrderBreakdown? Breakdown = null,
    IReadOnlyList<OrderChargeSnapshot>? Charges = null,
    bool PriceHeld = false) : IDomainEvent;

/// <remarks><paramref name="Revision"/> defaulted: a row older than it was packed unamended (ADR-319).
/// </remarks>
/// <param name="SupplementSequences">The supplements it was paid by; null on an older row (ADR-411).</param>
public sealed record OrderPackedDomainEvent(
    OrderId OrderId,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt,
    int Revision = 0,
    OrderBreakdown? Breakdown = null,
    IReadOnlyList<OrderChargeSnapshot>? Charges = null,
    CustomerId? CustomerId = null,
    IReadOnlyList<int>? SupplementSequences = null) : IDomainEvent;

/// <param name="SupplementSequence">The supplement paid for it, or null where none was (ADR-379).</param>
/// <param name="OrderedTotal">What it came to at the quantities it was placed with; null on an older row.</param>
public sealed record OrderAmendedDomainEvent(
    OrderId OrderId,
    int Revision,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    DateTimeOffset OccurredAt,
    OrderBreakdown? Breakdown = null,
    IReadOnlyList<OrderChargeSnapshot>? Charges = null,
    int? SupplementSequence = null,
    Money? OrderedTotal = null) : IDomainEvent;

/// <summary>A line as a proposal would leave it, beside what it holds now; zero for one not on the order yet.</summary>
public sealed record ProposedLineSnapshot(
    OrderLineId LineId,
    ProductId ProductId,
    string Unit,
    decimal CurrentQuantity,
    decimal Quantity,
    Money UnitPrice,
    OrderLineId? Replaces = null,
    string? ProductName = null,
    LineTax? Tax = null,
    Money? Discount = null);

/// <param name="Total">What the order would come to, not what it comes to now.</param>
public sealed record OrderAmendmentProposedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    Money Total,
    Money HeldAmount,
    IReadOnlyList<ProposedLineSnapshot> Lines,
    DateTimeOffset ExpiresAt,
    DateTimeOffset OccurredAt,
    OrderBreakdown? Breakdown = null,
    IReadOnlyList<OrderChargeSnapshot>? Charges = null) : IDomainEvent;

/// <remarks>The <see cref="OrderAmendedDomainEvent"/> of the same unit of work carries the lines (ADR-335), or, where
/// there is a <paramref name="Supplement"/>, the one raised once it is paid (ADR-379).</remarks>
/// <param name="ProposedAt">Null on an older row.</param>
public sealed record OrderAmendmentAcceptedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    Money Total,
    DateTimeOffset OccurredAt,
    Supplement? Supplement = null,
    DateTimeOffset? ProposedAt = null) : IDomainEvent;

/// <summary>The payment an accepted proposal waits for, and how long (ADR-379).</summary>
/// <param name="Sequence">Its number within the order, one or more (ADR-372).</param>
public sealed record Supplement(int Sequence, Money Amount, DateTimeOffset ExpiresAt);

/// <param name="Outcome">Any final state but <see cref="ProposalState.Accepted"/>.</param>
/// <param name="SupplementSequence">The payment no longer wanted, or null where none was asked for.</param>
public sealed record OrderAmendmentClosedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    ProposalState Outcome,
    DateTimeOffset OccurredAt,
    int? SupplementSequence = null) : IDomainEvent;

/// <summary>The held prices were still the current ones, so they are held for longer.</summary>
public sealed record OrderPriceHoldExtendedDomainEvent(
    OrderId OrderId,
    int Attempt,
    DateTimeOffset PriceHeldUntil,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>The held prices are no longer the current ones; the order has not changed.</summary>
public sealed record OrderPricesMovedDomainEvent(
    OrderId OrderId,
    int Attempt,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A line whose price is proposed, with what a unit was held at.</summary>
public sealed record ProposedPriceSnapshot(
    OrderLineId LineId,
    ProductId ProductId,
    Money HeldUnitPrice,
    Money UnitPrice);

/// <param name="Attempt">The one an acceptance starts.</param>
/// <param name="Total">What the order would come to, not what it comes to now.</param>
public sealed record OrderPriceProposedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    int Attempt,
    Money HeldTotal,
    Money Total,
    Money HeldAuthorisationAmount,
    Money AuthorisationAmount,
    IReadOnlyList<ProposedPriceSnapshot> Lines,
    DateTimeOffset ExpiresAt,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <param name="Outcome">Any final state a price proposal has, <see cref="ProposalState.Accepted"/> included.</param>
/// <param name="ProposedAt">Null on an older row.</param>
public sealed record OrderPriceProposalClosedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    ProposalState Outcome,
    DateTimeOffset OccurredAt,
    DateTimeOffset? ProposedAt = null) : IDomainEvent;

/// <param name="Attempt">The payment attempt the new amounts are for.</param>
/// <param name="ProposalId">What the customer accepted, or null where nobody was asked.</param>
public sealed record OrderRepricedDomainEvent(
    OrderId OrderId,
    int Attempt,
    Money Total,
    Money AuthorisationAmount,
    OrderBreakdown Breakdown,
    IReadOnlyList<OrderLineSnapshot> Lines,
    DateTimeOffset PriceHeldUntil,
    Money PreviousTotal,
    ProposalId? ProposalId,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A packer took an order whose last claim nobody renewed or gave up; no service subscribes to it.</summary>
/// <remarks>A lapse writes nothing, so it is known only here, when the order is next taken (ADR-330).</remarks>
public sealed record PackingClaimLapsedDomainEvent(
    OrderId OrderId,
    DateTimeOffset ClaimedAt,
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

/// <param name="PriceHeld">As on <see cref="OrderConfirmedDomainEvent"/>.</param>
public sealed record OrderCancelledDomainEvent(
    OrderId OrderId,
    CustomerId CustomerId,
    CancellationReason Reason,
    CancellationOrigin Origin,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt,
    bool PriceHeld = false) : IDomainEvent;

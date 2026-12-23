namespace Ordering.Application.Orders.Packing.GetPackingOrder;

/// <summary>What packing an order needs, and no customer, address or contact (ADR-330).</summary>
/// <param name="ClaimedBy"><c>caller</c>, <c>another</c>, or null for an order nobody holds.</param>
/// <param name="ClaimLapsesAt">When that claim lapses unless it is renewed.</param>
/// <param name="Substitution">The customer's answer, a <see cref="SubstitutionPolicies"/> code (ADR-334).</param>
/// <param name="Proposal">The last amendment the customer was asked about, or null for none (ADR-335).</param>
public sealed record PackingOrder(
    Guid OrderId,
    DateTimeOffset PlacedAt,
    string Currency,
    decimal HeldAmount,
    decimal Total,
    int Revision,
    string? ClaimedBy,
    DateTimeOffset? ClaimLapsesAt,
    string Substitution,
    IReadOnlyList<PackingLine> Lines,
    PackingProposal? Proposal);

/// <summary>An amendment put to the customer: open, or what became of it (ADR-335).</summary>
/// <param name="State">A <see cref="ProposalStates"/> code.</param>
/// <param name="Total">What the order would come to, or came to once it was accepted.</param>
/// <param name="ExpiresAt">When it can no longer be accepted.</param>
/// <param name="SupplementAmount">What its customer pays before it is applied, or null for nothing (ADR-374).</param>
/// <param name="PaymentExpiresAt">When it closes unless that is paid.</param>
/// <param name="Lines">The lines it moves or adds, and no other.</param>
public sealed record PackingProposal(
    Guid ProposalId,
    string State,
    decimal Total,
    DateTimeOffset ProposedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? ClosedAt,
    decimal? SupplementAmount,
    DateTimeOffset? PaymentExpiresAt,
    IReadOnlyList<PackingProposalLine> Lines);

/// <param name="Quantity">What the line would hold, zero for one taken out.</param>
public sealed record PackingProposalLine(
    Guid LineId,
    Guid ProductId,
    string? ProductName,
    string Unit,
    decimal Quantity,
    Guid? ReplacesLineId);

/// <summary>A line to pack, its quantities in <paramref name="Unit"/>, a <c>UnitsOfMeasure</c> code.</summary>
/// <param name="ProductName">The name the product has now, or null where none has reached Ordering (ADR-333).</param>
/// <param name="QuantityStep">The step the product is ordered in, or null where none was published (ADR-311).</param>
/// <param name="UpperBound">The most it may be packed as without asking the customer (ADR-315, ADR-335).</param>
/// <param name="LocationId">Where it is taken from, null on an order confirmed before ADR-358.</param>
public sealed record PackingLine(
    Guid LineId,
    Guid ProductId,
    string? ProductName,
    string Unit,
    decimal? QuantityStep,
    decimal OrderedQuantity,
    decimal Quantity,
    decimal UpperBound,
    Guid? ReplacesLineId,
    Guid? LocationId,
    IReadOnlyList<PackingBatch> Batches);

/// <summary>A batch the packer said the line was taken from (ADR-359).</summary>
public sealed record PackingBatch(string Code, decimal Quantity);

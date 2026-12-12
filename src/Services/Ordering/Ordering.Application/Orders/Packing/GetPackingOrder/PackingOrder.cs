namespace Ordering.Application.Orders.Packing.GetPackingOrder;

/// <summary>What packing an order needs, and no customer, address or contact (ADR-330).</summary>
/// <param name="HeldAmount">What Payments authorised, which no amendment may pass (ADR-315).</param>
/// <param name="ClaimedBy"><c>caller</c>, <c>another</c>, or null for an order nobody holds.</param>
/// <param name="ClaimLapsesAt">When that claim lapses unless it is taken again or the order amended.</param>
/// <param name="Substitution">The customer's answer, a <see cref="SubstitutionPolicies"/> code (ADR-334).</param>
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
    IReadOnlyList<PackingLine> Lines);

/// <summary>A line to pack, its quantities in <paramref name="Unit"/>, a <c>UnitsOfMeasure</c> code.</summary>
/// <param name="ProductName">The name the product has now, or null where none has reached Ordering (ADR-333).</param>
/// <param name="QuantityStep">The step the product is ordered in, or null where none was published (ADR-311).</param>
/// <param name="UpperBound">The most it may be packed as (ADR-315).</param>
/// <param name="ReplacesLineId">The line it was packed in place of, or null (ADR-334).</param>
public sealed record PackingLine(
    Guid LineId,
    Guid ProductId,
    string? ProductName,
    string Unit,
    decimal? QuantityStep,
    decimal OrderedQuantity,
    decimal Quantity,
    decimal UpperBound,
    Guid? ReplacesLineId);

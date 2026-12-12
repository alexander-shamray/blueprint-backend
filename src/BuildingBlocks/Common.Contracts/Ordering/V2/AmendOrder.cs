namespace Common.Contracts.Ordering.V2;

/// <summary>Sent by a picking service, on Ordering's queue, never published (ADR-319, ADR-330).</summary>
/// <remarks>Keyed by <paramref name="AmendmentId"/>, which the order keeps, so a repeat sent under a new transport id
/// still changes nothing (ADR-319).</remarks>
public sealed record AmendOrder(Guid OrderId, Guid AmendmentId, IReadOnlyList<LineQuantity> Lines);

/// <summary>A line of the order by its id, and what it now holds; zero removes it from the total (ADR-319).</summary>
public sealed record LineQuantity(Guid LineId, decimal Quantity);

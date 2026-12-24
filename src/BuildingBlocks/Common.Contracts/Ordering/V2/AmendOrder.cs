namespace Common.Contracts.Ordering.V2;

/// <summary>Sent by a picking service, on Ordering's picking queue, never published (ADR-319, ADR-338).</summary>
/// <remarks>Keyed by <paramref name="AmendmentId"/>, which the order keeps, so a repeat sent under a new transport id
/// still changes nothing (ADR-319).</remarks>
public sealed record AmendOrder(Guid OrderId, Guid AmendmentId, IReadOnlyList<LineQuantity> Lines)
{
    /// <summary>The products the customer did not order, taken only where they allowed it (ADR-334).</summary>
    public IReadOnlyList<AddedLine>? Added { get; init; }
}

/// <summary>A line of the order by its id, and what it now holds; zero removes it from the total (ADR-319).</summary>
public sealed record LineQuantity(Guid LineId, decimal Quantity)
{
    /// <summary>Where the line is now filled from, any location of Inventory's; absent leaves it where it is. What
    /// Inventory holds of it and cannot move is answered by its <c>StockMoveFailed</c> (ADR-381).</summary>
    public Guid? LocationId { get; init; }
}

/// <summary>A product to put on the order, in place of the line it names or beside them all (ADR-334).</summary>
/// <remarks>No price: the order takes the one Ordering holds (ADR-334).</remarks>
public sealed record AddedLine(Guid ProductId, decimal Quantity, Guid? ReplacesLineId)
{
    /// <summary>Which of the order's locations it was taken from; may be absent where the order has one, or where it
    /// replaces a line (ADR-358).</summary>
    public Guid? LocationId { get; init; }
}

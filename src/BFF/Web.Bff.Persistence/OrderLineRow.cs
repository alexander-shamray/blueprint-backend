namespace Web.Bff.Persistence;

/// <summary>One line an order was placed with, or packed to at its last revision, keyed by its position in the
/// event's list (ADR-051, ADR-324).</summary>
public sealed class OrderLineRow
{
    public Guid OrderId { get; private set; }

    public int LineNumber { get; private set; }

    public Guid ProductId { get; private set; }

    /// <summary>The UN/CEFACT code the quantities count; null on a line the release before wrote (ADR-329).</summary>
    public string? Unit { get; private set; }

    /// <summary>What was asked for, which an amendment leaves; null as <see cref="Unit"/> is.</summary>
    public decimal? OrderedQuantity { get; private set; }

    public decimal Quantity { get; private set; }

    public decimal UnitPrice { get; private set; }
}

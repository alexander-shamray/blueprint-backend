namespace Web.Bff.Persistence;

/// <summary>One line an order was placed with, or packed to at its last revision, keyed by its position in the
/// event's list (ADR-051, ADR-323).</summary>
public sealed class OrderLineRow
{
    public Guid OrderId { get; private set; }

    public int LineNumber { get; private set; }

    public Guid ProductId { get; private set; }

    public decimal Quantity { get; private set; }

    public decimal UnitPrice { get; private set; }
}

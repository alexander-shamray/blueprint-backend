namespace Exchange.Domain.Flows;

/// <summary>What an import reads, in the order a cycle reads it: a price or a figure needs its product (ADR-368).
/// </summary>
public enum FlowKind
{
    Products,
    Prices,
    Stock
}

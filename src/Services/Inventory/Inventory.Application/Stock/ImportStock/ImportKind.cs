namespace Inventory.Application.Stock.ImportStock;

/// <summary>What a read's silence about a batch means (ADR-332).</summary>
public enum ImportKind
{
    /// <summary>The batch has not changed.</summary>
    Changes,

    /// <summary>There is none of the batch at the location.</summary>
    Snapshot
}

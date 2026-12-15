namespace Ordering.Domain.RegularPurchases;

/// <summary>Where a customer stands with a product they buy regularly, by its estimate (ADR-353).</summary>
public enum Supply
{
    Stocked,
    RunningOut,

    /// <summary>Overdue by more than the usual interval: they have stopped, or buy it elsewhere.</summary>
    Lapsed
}

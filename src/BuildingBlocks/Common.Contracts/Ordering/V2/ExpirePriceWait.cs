namespace Common.Contracts.Ordering.V2;

/// <summary>Sent by Ordering to itself when an unpaid order has waited long enough to be priced again or answered
/// for, never published.</summary>
/// <param name="Attempt">The attempt at the order's first payment that ended; an order a later one began for is left
/// alone.</param>
public sealed record ExpirePriceWait(Guid OrderId, int Attempt);

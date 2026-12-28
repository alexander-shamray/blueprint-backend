namespace Common.Contracts.Ordering.V2;

/// <summary>Sent by Ordering to itself once no payment at an unpaid order's held prices can land, never published.
/// </summary>
/// <param name="Attempt">The attempt at the order's first payment to begin, one above the one that ended.</param>
/// <remarks>Answered by <see cref="OrderRepriced"/>, <see cref="OrderPriceProposed"/> or a cancellation.</remarks>
public sealed record RepriceOrder(Guid OrderId, int Attempt);

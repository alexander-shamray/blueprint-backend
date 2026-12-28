namespace Common.Contracts.Ordering.V2;

/// <summary>Sent by Ordering to itself when an unpaid order's hold ends, never published.</summary>
/// <param name="Attempt">The attempt at the order's first payment that is under way.</param>
/// <remarks>Answered by <see cref="OrderPriceHoldExtended"/>, <see cref="OrderPricesMoved"/> or a cancellation.
/// </remarks>
public sealed record CheckHeldPrices(Guid OrderId, int Attempt);

using Common.Application;

namespace Ordering.Application.Orders.CancelUnfilledOrder;

/// <summary>End an order nothing of which was found; a picking service on Ordering's queue says so (ADR-394).</summary>
/// <remarks>No <c>CommandOrigin</c>: the queue is its one way in. Not <c>IIdempotentCommand</c>: ending a cancelled
/// order changes nothing (ADR-394).</remarks>
public sealed record CancelUnfilledOrderCommand(Guid OrderId) : ICommand<Result>;

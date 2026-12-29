using Common.Application;

namespace Ordering.Application.Orders.CancelUnfilledOrder;

/// <summary>End an order nothing of which was found; a picking service on Ordering's queue says so (ADR-394).</summary>
/// <remarks>No <c>CommandOrigin</c>: the queue is its one way in. Not <c>IIdempotentCommand</c>: ending a cancelled
/// order changes nothing (ADR-394).</remarks>
/// <param name="Revision">The order's revision the sender decided on, or null where it does not say (ADR-433).</param>
public sealed record CancelUnfilledOrderCommand(Guid OrderId, int? Revision = null) : ICommand<Result>;

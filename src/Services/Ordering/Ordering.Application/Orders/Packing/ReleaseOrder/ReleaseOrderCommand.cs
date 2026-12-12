using Common.Application;

namespace Ordering.Application.Orders.Packing.ReleaseOrder;

/// <summary>Give up the caller's claim on an order (ADR-330).</summary>
/// <remarks>Not <c>IIdempotentCommand</c>: releasing an order nobody holds changes nothing (ADR-330).</remarks>
public sealed record ReleaseOrderCommand(Guid OrderId) : ICommand<Result>;

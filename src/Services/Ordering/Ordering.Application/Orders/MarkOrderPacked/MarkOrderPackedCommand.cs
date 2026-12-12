using Common.Application;
using Ordering.Application.Orders.CancelOrder;

namespace Ordering.Application.Orders.MarkOrderPacked;

/// <summary>Record that an order's content is final: the packer holding it says so, or a picking service on
/// Ordering's queue (ADR-314, ADR-330).</summary>
/// <remarks>Not <c>IIdempotentCommand</c>: packing a packed order changes nothing (ADR-314).</remarks>
public sealed record MarkOrderPackedCommand(Guid OrderId, CommandOrigin InitiatedBy) : ICommand<Result>;

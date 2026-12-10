using Common.Application;

namespace Ordering.Application.Orders.MarkOrderPacked;

/// <summary>Record that an order's content is final: whoever packs it says so, on Ordering's queue (ADR-314).</summary>
public sealed record MarkOrderPackedCommand(Guid OrderId) : ICommand<Result>;

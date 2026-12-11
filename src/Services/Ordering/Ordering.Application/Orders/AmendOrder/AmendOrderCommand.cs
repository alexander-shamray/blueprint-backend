using Common.Application;

namespace Ordering.Application.Orders.AmendOrder;

/// <summary>Move a confirmed order's lines to what was packed: whoever packs it says so, on Ordering's queue
/// (ADR-319).</summary>
/// <remarks>No <c>IIdempotentCommand</c>: only a consumer reaches it (ADR-058), and the order keeps
/// <paramref name="AmendmentId"/> itself.</remarks>
public sealed record AmendOrderCommand(Guid OrderId, Guid AmendmentId, IReadOnlyList<AmendedQuantity> Lines)
    : ICommand<Result>;

/// <summary>A line of the order by its id, and the quantity it now holds.</summary>
public sealed record AmendedQuantity(Guid LineId, decimal Quantity);

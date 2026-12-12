using Common.Application;
using Ordering.Application.Orders.CancelOrder;

namespace Ordering.Application.Orders.AmendOrder;

/// <summary>Move a confirmed order's lines to what was packed: the packer holding it says so, or a picking service
/// on Ordering's queue (ADR-319, ADR-330).</summary>
/// <remarks>No <c>IIdempotentCommand</c>: the order keeps <paramref name="AmendmentId"/> itself (ADR-319).</remarks>
public sealed record AmendOrderCommand(
    Guid OrderId,
    Guid AmendmentId,
    IReadOnlyList<AmendedQuantity> Lines,
    CommandOrigin InitiatedBy) : ICommand<Result>;

/// <summary>A line of the order by its id, and the quantity it now holds.</summary>
/// <param name="Quantity">Nullable, so an omitted one is a field-keyed 400 rather than a line taken out.</param>
public sealed record AmendedQuantity(Guid LineId, decimal? Quantity);

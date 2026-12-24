using Common.Application;
using Ordering.Application.Orders.CancelOrder;

namespace Ordering.Application.Orders.AmendOrder;

/// <summary>Move a confirmed order's lines to what was packed, or ask its customer where they have to agree: the
/// packer holding it says so, or a picking service on Ordering's queue (ADR-319, ADR-330, ADR-335).</summary>
/// <remarks>No <c>IIdempotentCommand</c>: the order keeps <paramref name="AmendmentId"/> itself (ADR-319).</remarks>
/// <param name="Added">The products put on the order that the customer did not order (ADR-334).</param>
public sealed record AmendOrderCommand(
    Guid OrderId,
    Guid AmendmentId,
    IReadOnlyList<AmendedQuantity> Lines,
    CommandOrigin InitiatedBy,
    IReadOnlyList<AddedProduct>? Added = null) : ICommand<Result>;

/// <summary>A line of the order by its id, and the quantity it now holds.</summary>
/// <param name="Quantity">Nullable, so an omitted one is a field-keyed 400 rather than a line taken out.</param>
/// <param name="LocationId">Where the line is now filled from, or null where that stays (ADR-381).</param>
public sealed record AmendedQuantity(Guid LineId, decimal? Quantity, Guid? LocationId = null);

/// <summary>A product and how much of it was packed; the price is Ordering's own (ADR-334).</summary>
/// <param name="Quantity">Nullable for <see cref="AmendedQuantity"/>'s reason.</param>
/// <param name="ReplacesLineId">The line it goes in place of, or null for one beside them.</param>
/// <param name="LocationId">Which of the order's locations it came from, where it has several (ADR-358).</param>
public sealed record AddedProduct(
    Guid ProductId,
    decimal? Quantity,
    Guid? ReplacesLineId = null,
    Guid? LocationId = null);

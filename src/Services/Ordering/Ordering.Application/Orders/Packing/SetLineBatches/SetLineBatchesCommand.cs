using Common.Application;

namespace Ordering.Application.Orders.Packing.SetLineBatches;

/// <summary>Say which batches a line of a confirmed order is packed from (ADR-359).</summary>
/// <remarks>Not <c>IIdempotentCommand</c>: it states them whole, so a repeat changes nothing (ADR-359).</remarks>
/// <param name="Batches">In place of what was said before; none takes it back.</param>
public sealed record SetLineBatchesCommand(Guid OrderId, Guid LineId, IReadOnlyList<TakenBatch> Batches)
    : ICommand<Result>;

/// <summary>A batch code as it was scanned, and how much of the line came from it.</summary>
/// <param name="Quantity">Nullable, so an omitted one is a field-keyed 400 rather than nothing taken.</param>
public sealed record TakenBatch(string Code, decimal? Quantity);

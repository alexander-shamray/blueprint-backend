using Common.Application;

namespace Ordering.Application.Orders.ReturnMovedLines;

/// <summary>Put lines Inventory could not hold where an amendment said back where they are held (ADR-381).</summary>
/// <remarks>Not <c>IIdempotentCommand</c>: a line put back is no longer where it was asked to be (ADR-381).</remarks>
/// <param name="Revision">The order's revision Inventory answered.</param>
public sealed record ReturnMovedLinesCommand(Guid OrderId, int Revision, IReadOnlyList<ReturnedLine> Lines)
    : ICommand<Result>;

/// <param name="Asked">Where the amendment said the product is.</param>
/// <param name="HeldAt">Where Inventory still holds it.</param>
public sealed record ReturnedLine(Guid ProductId, Guid Asked, Guid HeldAt);

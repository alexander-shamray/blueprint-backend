using Common.Application;

namespace Ordering.Application.Orders.ReturnMovedLines;

/// <summary>Inventory could not hold these lines where an amendment put them (ADR-380); not a contract (§3.2).</summary>
/// <remarks>Not <c>IIdempotentCommand</c>: a line already put back is not where it was asked to be held.</remarks>
public sealed record ReturnMovedLinesCommand(Guid OrderId, IReadOnlyList<ReturnedLine> Lines) : ICommand<Result>;

/// <param name="Asked">Where the amendment said the product is.</param>
/// <param name="HeldAt">Where Inventory still holds it.</param>
public sealed record ReturnedLine(Guid ProductId, Guid Asked, Guid HeldAt);

using Common.Application;

namespace Ordering.Application.Orders.RepriceOrder;

/// <summary>No payment at an unpaid order's held prices can land any more, so it may take the current ones.</summary>
/// <param name="Attempt">The payment attempt to begin.</param>
/// <remarks>Not <see cref="IIdempotentCommand"/>: the attempt says whether it was done.</remarks>
public sealed record RepriceOrderCommand(Guid OrderId, int Attempt) : ICommand<Result>;

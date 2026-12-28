using Common.Application;

namespace Ordering.Application.Orders.ExpirePriceWait;

/// <summary>An unpaid order has waited long enough to be priced again, or for its customer's answer.</summary>
/// <param name="Attempt">The payment attempt that ended.</param>
/// <remarks>Not <see cref="IIdempotentCommand"/>: an order that went on or was cancelled is left as it is.</remarks>
public sealed record ExpirePriceWaitCommand(Guid OrderId, int Attempt) : ICommand<Result>;

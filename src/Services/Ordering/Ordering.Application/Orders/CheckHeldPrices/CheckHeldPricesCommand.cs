using Common.Application;

namespace Ordering.Application.Orders.CheckHeldPrices;

/// <summary>An unpaid order's hold has ended, so its prices are looked at again.</summary>
/// <remarks>Not <see cref="IIdempotentCommand"/>: a repeat compares again and answers as it now stands.</remarks>
public sealed record CheckHeldPricesCommand(Guid OrderId, int Attempt) : ICommand<Result>;

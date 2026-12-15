using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.AddRunningOut;

/// <summary>Puts what the caller is running out of in their cart (ADR-353).</summary>
/// <param name="Currency">What the client shows prices in, as a line's is.</param>
public sealed record AddRunningOutCommand(string Currency) : ICommand<Result<RunningOutAdded>>;

/// <param name="LeftOut">Running out too, but not sold in the currency, or with no room in the cart.</param>
public sealed record RunningOutAdded(IReadOnlyList<ProductId> Added, IReadOnlyList<ProductId> LeftOut);

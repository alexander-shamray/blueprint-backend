using Common.Application;

namespace Ordering.Application.Carts.Visitors.OpenVisitorCart;

/// <summary>Opens a visitor's cart with its first product and answers the token that names it, once (ADR-350).
/// </summary>
public sealed record OpenVisitorCartCommand(Guid ProductId, decimal Quantity, string Currency)
    : ICommand<Result<string>>, ICartLineChange;

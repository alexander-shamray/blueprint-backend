using Common.Application;

namespace Ordering.Application.Carts.EmptyCart;

/// <summary>Takes everything out of the caller's cart, the codes and the destination with the lines.</summary>
public sealed record EmptyCartCommand : ICommand<Result>;

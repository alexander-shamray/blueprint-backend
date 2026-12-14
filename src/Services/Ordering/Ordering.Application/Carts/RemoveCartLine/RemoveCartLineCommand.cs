using Common.Application;

namespace Ordering.Application.Carts.RemoveCartLine;

/// <summary>Takes a product out of the caller's cart; one that is not in it is out already.</summary>
public sealed record RemoveCartLineCommand(Guid ProductId) : ICommand<Result>;

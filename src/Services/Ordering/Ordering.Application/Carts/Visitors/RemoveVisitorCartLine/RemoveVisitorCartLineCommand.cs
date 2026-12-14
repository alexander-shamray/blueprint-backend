using Common.Application;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Visitors.RemoveVisitorCartLine;

/// <summary>Takes a product out of a visitor's cart; one that is not in it is out already.</summary>
public sealed record RemoveVisitorCartLineCommand(VisitorCartKey? Cart, Guid ProductId) : ICommand<Result>;

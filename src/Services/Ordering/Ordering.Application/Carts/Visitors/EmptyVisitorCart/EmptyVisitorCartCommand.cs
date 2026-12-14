using Common.Application;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Visitors.EmptyVisitorCart;

/// <summary>Takes everything out of a visitor's cart, whose token still names it.</summary>
public sealed record EmptyVisitorCartCommand(VisitorCartKey? Cart) : ICommand<Result>;

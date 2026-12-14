using Common.Application;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.MergeVisitorCart;

/// <summary>Folds the cart a visitor filled into the one of the customer they signed in as (ADR-350).</summary>
public sealed record MergeVisitorCartCommand(VisitorCartKey? Visitor) : ICommand<Result<CartLeftOut>>;

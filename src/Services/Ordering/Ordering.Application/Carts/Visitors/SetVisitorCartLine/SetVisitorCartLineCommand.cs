using Common.Application;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Visitors.SetVisitorCartLine;

/// <summary>Puts a product in a visitor's cart at this quantity, whatever it was at (ADR-350).</summary>
public sealed record SetVisitorCartLineCommand(
    VisitorCartKey? Cart,
    Guid ProductId,
    decimal Quantity,
    string Currency) : ICommand<Result>, ICartLineChange;

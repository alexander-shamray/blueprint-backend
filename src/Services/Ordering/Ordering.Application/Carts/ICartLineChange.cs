using Common.Application;
using Common.Contracts.Ordering.V1;
using FluentValidation;
using Ordering.Application.Orders;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts;

/// <summary>A product put in a cart at a quantity, whichever kind of cart it is (ADR-350).</summary>
public interface ICartLineChange
{
    Guid ProductId { get; }

    decimal Quantity { get; }

    string Currency { get; }
}

/// <summary>The bounds an order's line has, so a cart holds none that no order could (ADR-045).</summary>
public abstract class CartLineChangeValidator<TChange> : AbstractValidator<TChange>
    where TChange : class, ICartLineChange
{
    protected CartLineChangeValidator()
    {
        RuleFor(x => x.ProductId).NotEmpty();
        RuleFor(x => x.Quantity).GreaterThan(0m).LessThanOrEqualTo(OrderLimits.MaxQuantity);
        RuleFor(x => x.Currency).NotEmpty().Matches(@"^[A-Za-z]{3}\z");
    }
}

internal static class CartLineChanges
{
    /// <summary>Takes a product nobody can order, which the view says of it, since a price may yet arrive (§6.6).
    /// </summary>
    internal static Result Put(this CartState cart, ICartLineChange change, DateTimeOffset now) =>
        cart.Put(new ProductId(change.ProductId), change.Quantity, change.Currency, now);

    internal static Result Put(
        this CartState cart,
        ProductId product,
        decimal quantity,
        string currency,
        DateTimeOffset now)
    {
        if (!cart.Holds(product) && cart.Lines.Count >= OrderLimits.MaxLines)
            return Result.Failure(OrderErrors.CartFull);

        cart.Set(product, quantity, currency, now);

        return Result.Success();
    }
}

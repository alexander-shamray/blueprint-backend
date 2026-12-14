using Common.Application;
using Common.Contracts.Ordering.V1;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.MergeVisitorCart;

/// <summary>Deletes the visitor's cart as it goes, so a repeat finds nothing left to fold (ADR-350).</summary>
public sealed class MergeVisitorCartHandler(
    ICartRepository carts,
    IVisitorCartRepository visitors,
    IPersonalDataErasureRepository erasures,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<MergeVisitorCartCommand, Result<CartLeftOut>>
{
    public async Task<Result<CartLeftOut>> HandleAsync(MergeVisitorCartCommand command, CancellationToken ct)
    {
        CustomerId customer = new(currentUser.Id);
        await erasures.LockSubjectAsync(customer.Value, ct);   // ADR-137

        VisitorCart? visitor = command.Visitor is { } key ? await visitors.GetAsync(key, ct) : null;
        if (visitor is null)
            return Result.Success(CartLeftOut.Nothing);

        DateTimeOffset now = clock.GetUtcNow();
        Cart? cart = await carts.GetAsync(customer, ct);
        if (cart is null)
        {
            cart = Cart.Open(customer, visitor.Currency, now);
            carts.Add(cart);
        }

        CartLeftOut leftOut = cart.Merge(visitor, OrderLimits.MaxLines, PlaceOrderValidator.MaxCodes, now);
        visitors.Remove(visitor);

        return Result.Success(leftOut);
    }
}

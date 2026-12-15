using Common.Application;
using Ordering.Application.Orders;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.Sharing.SettleDifference;

/// <summary>A difference settled already stays settled, so a repeat undoes no later change (ADR-355).</summary>
public sealed class SettleDifferenceHandler(
    ICartRepository carts,
    IReturnedCartRepository returns,
    IPersonalDataErasureRepository erasures,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<SettleDifferenceCommand, Result>
{
    public async Task<Result> HandleAsync(SettleDifferenceCommand command, CancellationToken ct)
    {
        CustomerId customer = new(currentUser.Id);
        await erasures.LockSubjectAsync(customer.Value, ct);   // ADR-137

        ReturnedCart? returned = await returns.GetAsync(command.ReturnedCartId, customer, ct);
        if (returned is null)
            return Result.Failure(OrderErrors.ReturnedCartNotFound);

        ProductId product = new(command.ProductId);
        if (returned.Find(product) is not { } difference)
            return Result.Success();

        if (command.Apply is true)
        {
            Result applied = await ApplyAsync(difference, returned.Currency, customer, ct);
            if (applied.IsFailure)
                return applied;
        }

        returned.Settle(product);

        return Result.Success();
    }

    private async Task<Result> ApplyAsync(
        CartDifference difference,
        string currency,
        CustomerId customer,
        CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow();
        Cart? cart = await carts.GetAsync(customer, ct);
        if (difference.Returned is not { } quantity)
        {
            cart?.Remove(difference.Product, now);
            return Result.Success();
        }

        if (cart is null)
        {
            cart = Cart.Open(customer, currency, now);
            carts.Add(cart);
        }

        return cart.Put(difference.Product, quantity, cart.Currency, now);
    }
}

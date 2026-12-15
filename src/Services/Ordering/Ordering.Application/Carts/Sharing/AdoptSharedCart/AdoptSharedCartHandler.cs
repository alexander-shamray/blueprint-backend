using Common.Application;
using Ordering.Application.Orders;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.Sharing.AdoptSharedCart;

/// <summary>A cart that holds this link's copy already is left as it is, so a repeat undoes no edit (ADR-355).
/// </summary>
public sealed class AdoptSharedCartHandler(
    ICartRepository carts,
    ISharedCartRepository shares,
    IPersonalDataErasureRepository erasures,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<AdoptSharedCartCommand, Result>
{
    public async Task<Result> HandleAsync(AdoptSharedCartCommand command, CancellationToken ct)
    {
        CustomerId customer = new(currentUser.Id);
        await erasures.LockSubjectAsync(customer.Value, ct);   // ADR-137

        DateTimeOffset now = clock.GetUtcNow();
        SharedCart? shared = command.Key is { } key ? await shares.GetAsync(key, ct) : null;
        if (shared is null)
            return Result.Failure(OrderErrors.SharedCartNotFound);
        if (!shared.IsOpenAt(now))
            return Result.Failure(OrderErrors.SharedCartExpired);
        if (shared.Sender == customer)
            return Result.Failure(OrderErrors.SharedCartOwn);

        Cart? cart = await carts.GetAsync(customer, ct);
        if (cart is null)
        {
            cart = Cart.Open(customer, shared.Currency, now);
            carts.Add(cart);
        }

        if (cart.CopyOf == shared.Key && cart.Lines.Count > 0)
            return Result.Success();
        if (cart.Lines.Count > 0 && !command.Replace)
            return Result.Failure(OrderErrors.CartNotEmpty);

        cart.Adopt(shared, now);

        return Result.Success();
    }
}

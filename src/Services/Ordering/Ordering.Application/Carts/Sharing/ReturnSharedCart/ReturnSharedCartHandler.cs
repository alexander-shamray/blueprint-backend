using Common.Application;
using Ordering.Application.Orders;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.Sharing.ReturnSharedCart;

/// <summary>The caller's cart stays theirs, and may be edited and returned again (ADR-355).</summary>
public sealed class ReturnSharedCartHandler(
    ICartRepository carts,
    ISharedCartRepository shares,
    IReturnedCartRepository returns,
    IPersonalDataErasureRepository erasures,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<ReturnSharedCartCommand, Result<int>>
{
    public async Task<Result<int>> HandleAsync(ReturnSharedCartCommand command, CancellationToken ct)
    {
        CustomerId customer = new(currentUser.Id);
        await erasures.LockSubjectAsync(customer.Value, ct);   // ADR-137

        Cart? cart = await carts.GetAsync(customer, ct);
        if (cart?.CopyOf is not { } key)
            return Result.Failure<int>(OrderErrors.CartNotACopy);
        if (command.Token is { } token && SharedCartToken.Read(token) != key)
            return Result.Failure<int>(OrderErrors.CartOtherCopy);

        DateTimeOffset now = clock.GetUtcNow();
        SharedCart? shared = await shares.GetAsync(key, ct);
        if (shared is null)
            return Result.Failure<int>(OrderErrors.SharedCartNotFound);
        if (!shared.IsOpenAt(now))
            return Result.Failure<int>(OrderErrors.SharedCartExpired);

        ReturnedCart? returned = await returns.GetAsync(key, customer, ct);
        if (returned is null)
            returns.Add(ReturnedCart.Of(shared, cart, now));
        else
            returned.Replace(shared, cart, now);

        return Result.Success(CartDifference.Between(shared.Lines, cart.Lines).Count);
    }
}

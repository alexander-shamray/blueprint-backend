using Common.Application;
using Ordering.Application.Orders;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.Sharing.ShareCart;

/// <summary>An unchanged cart keeps the link it has, so a repeat makes no second one (ADR-355).</summary>
public sealed class ShareCartHandler(
    ICartRepository carts,
    ISharedCartRepository shares,
    IPersonalDataErasureRepository erasures,
    SharedCartOptions options,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<ShareCartCommand, Result<CartShared>>
{
    /// <summary>Past it the link nearest its end goes, so sharing is never refused and the rows stay few.</summary>
    public const int MaxLinks = 20;

    public async Task<Result<CartShared>> HandleAsync(ShareCartCommand command, CancellationToken ct)
    {
        CustomerId customer = new(currentUser.Id);
        await erasures.LockSubjectAsync(customer.Value, ct);   // ADR-137

        Cart? cart = await carts.GetAsync(customer, ct);
        if (cart is null || cart.Lines.Count == 0)
            return Result.Failure<CartShared>(OrderErrors.CartEmpty);

        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset expiresAt = now + options.Window;
        IReadOnlyList<SharedCart> links = await shares.OfAsync(customer, ct);

        SharedCart? shared = links.FirstOrDefault(s => s.IsOpenAt(now) && s.Shows(cart));
        if (shared is null)
        {
            foreach (SharedCart oldest in links.OrderBy(s => s.ExpiresAt).Take(links.Count - MaxLinks + 1))
                shares.Remove(oldest);

            shared = SharedCart.Of(cart, SharedCartToken.Mint(), expiresAt);
            shares.Add(shared);
        }

        shared.KeepUntil(expiresAt);

        return Result.Success(new CartShared(shared.Key, shared.ExpiresAt));
    }
}

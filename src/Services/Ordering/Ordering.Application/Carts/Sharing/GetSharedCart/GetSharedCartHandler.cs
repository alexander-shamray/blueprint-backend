using Common.Application;
using Ordering.Application.Carts.GetCart;
using Ordering.Application.Orders;

namespace Ordering.Application.Carts.Sharing.GetSharedCart;

public sealed class GetSharedCartHandler(
    ISharedCartReader shares,
    CartPricer pricer,
    ICurrentUser currentUser,
    TimeProvider clock)
    : IQueryHandler<GetSharedCartQuery, Result<SharedCartView>>
{
    public async Task<Result<SharedCartView>> HandleAsync(GetSharedCartQuery query, CancellationToken ct)
    {
        SharedCartContents? shared = query.Key is { } key ? await shares.GetAsync(key, ct) : null;
        if (shared is null)
            return Result.Failure<SharedCartView>(OrderErrors.SharedCartNotFound);
        if (clock.GetUtcNow() >= shared.ExpiresAt)
            return Result.Failure<SharedCartView>(OrderErrors.SharedCartExpired);

        // No destination, without which an external pricing service is not asked (ADR-349), and no customer.
        CartView view = await pricer.ViewAsync(
            new CartContents(0, shared.Currency, shared.Lines, [], null),
            customer: null,
            ct);

        return Result.Success(
            new SharedCartView(
                currentUser.TryGetId(out Guid reader) && reader == shared.Sender.Value,
                shared.ExpiresAt,
                shared.Currency,
                view.Lines,
                view.Quote,
                view.Problem));
    }
}

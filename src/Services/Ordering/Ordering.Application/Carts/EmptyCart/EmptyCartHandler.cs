using Common.Application;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.EmptyCart;

public sealed class EmptyCartHandler(
    ICartRepository carts,
    IPersonalDataErasureRepository erasures,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<EmptyCartCommand, Result>
{
    public async Task<Result> HandleAsync(EmptyCartCommand command, CancellationToken ct)
    {
        await erasures.LockSubjectAsync(currentUser.Id, ct);   // ADR-137

        Cart? cart = await carts.GetAsync(new CustomerId(currentUser.Id), ct);
        cart?.Empty(clock.GetUtcNow());

        return Result.Success();
    }
}

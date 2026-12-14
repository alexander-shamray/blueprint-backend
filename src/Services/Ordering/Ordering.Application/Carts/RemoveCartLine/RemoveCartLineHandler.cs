using Common.Application;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.RemoveCartLine;

public sealed class RemoveCartLineHandler(
    ICartRepository carts,
    IPersonalDataErasureRepository erasures,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<RemoveCartLineCommand, Result>
{
    public async Task<Result> HandleAsync(RemoveCartLineCommand command, CancellationToken ct)
    {
        await erasures.LockSubjectAsync(currentUser.Id, ct);   // ADR-137

        Cart? cart = await carts.GetAsync(new CustomerId(currentUser.Id), ct);
        cart?.Remove(new ProductId(command.ProductId), clock.GetUtcNow());

        return Result.Success();
    }
}

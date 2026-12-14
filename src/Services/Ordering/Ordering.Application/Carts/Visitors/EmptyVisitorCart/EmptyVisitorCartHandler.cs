using Common.Application;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Visitors.EmptyVisitorCart;

public sealed class EmptyVisitorCartHandler(IVisitorCartRepository carts, TimeProvider clock)
    : ICommandHandler<EmptyVisitorCartCommand, Result>
{
    public async Task<Result> HandleAsync(EmptyVisitorCartCommand command, CancellationToken ct)
    {
        VisitorCart? cart = command.Cart is { } key ? await carts.GetAsync(key, ct) : null;
        cart?.Empty(clock.GetUtcNow());

        return Result.Success();
    }
}

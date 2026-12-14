using Common.Application;
using Ordering.Application.Orders;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Visitors.SetVisitorCartLine;

/// <summary>Opens no cart, which is another route's, under a limit of its own (ADR-350).</summary>
public sealed class SetVisitorCartLineHandler(IVisitorCartRepository carts, TimeProvider clock)
    : ICommandHandler<SetVisitorCartLineCommand, Result>
{
    public async Task<Result> HandleAsync(SetVisitorCartLineCommand command, CancellationToken ct)
    {
        VisitorCart? cart = command.Cart is { } key ? await carts.GetAsync(key, ct) : null;

        return cart is null
            ? Result.Failure(OrderErrors.VisitorCartNotFound)
            : cart.Put(command, clock.GetUtcNow());
    }
}

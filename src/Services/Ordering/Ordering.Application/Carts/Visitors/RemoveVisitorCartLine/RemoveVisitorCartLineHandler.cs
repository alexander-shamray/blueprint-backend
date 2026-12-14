using Common.Application;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.Visitors.RemoveVisitorCartLine;

public sealed class RemoveVisitorCartLineHandler(IVisitorCartRepository carts, TimeProvider clock)
    : ICommandHandler<RemoveVisitorCartLineCommand, Result>
{
    public async Task<Result> HandleAsync(RemoveVisitorCartLineCommand command, CancellationToken ct)
    {
        VisitorCart? cart = command.Cart is { } key ? await carts.GetAsync(key, ct) : null;
        cart?.Remove(new ProductId(command.ProductId), clock.GetUtcNow());

        return Result.Success();
    }
}

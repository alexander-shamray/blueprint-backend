using Common.Application;
using Ordering.Application.Orders;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Visitors.SetVisitorCartTerms;

public sealed class SetVisitorCartTermsHandler(IVisitorCartRepository carts, TimeProvider clock)
    : ICommandHandler<SetVisitorCartTermsCommand, Result>
{
    public async Task<Result> HandleAsync(SetVisitorCartTermsCommand command, CancellationToken ct)
    {
        VisitorCart? cart = command.Cart is { } key ? await carts.GetAsync(key, ct) : null;
        if (cart is null)
            return Result.Failure(OrderErrors.VisitorCartNotFound);

        cart.SetTerms(command.Currency, command.Codes ?? [], command.Destination, clock.GetUtcNow());

        return Result.Success();
    }
}

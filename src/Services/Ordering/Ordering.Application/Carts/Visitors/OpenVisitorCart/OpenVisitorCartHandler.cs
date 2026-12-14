using Common.Application;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Visitors.OpenVisitorCart;

public sealed class OpenVisitorCartHandler(IVisitorCartRepository carts, TimeProvider clock)
    : ICommandHandler<OpenVisitorCartCommand, Result<string>>
{
    public Task<Result<string>> HandleAsync(OpenVisitorCartCommand command, CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow();
        string token = VisitorToken.Mint();

        var cart = VisitorCart.Open(VisitorToken.KeyOf(token), command.Currency, now);
        Result put = cart.Put(command, now);
        if (put.IsFailure)
            return Task.FromResult(Result.Failure<string>(put.Error));

        carts.Add(cart);

        return Task.FromResult(Result.Success(token));
    }
}

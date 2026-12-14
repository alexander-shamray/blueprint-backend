using Common.Application;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.SetCartLine;

public sealed class SetCartLineHandler(
    ICartRepository carts,
    IPersonalDataErasureRepository erasures,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<SetCartLineCommand, Result>
{
    public async Task<Result> HandleAsync(SetCartLineCommand command, CancellationToken ct)
    {
        CustomerId customer = new(currentUser.Id);

        // The lock an order and an erasure take, so a cart changes before either or after it (ADR-137).
        await erasures.LockSubjectAsync(customer.Value, ct);

        DateTimeOffset now = clock.GetUtcNow();
        Cart? cart = await carts.GetAsync(customer, ct);
        if (cart is null)
        {
            cart = Cart.Open(customer, command.Currency, now);
            carts.Add(cart);
        }

        return cart.Put(command, now);
    }
}

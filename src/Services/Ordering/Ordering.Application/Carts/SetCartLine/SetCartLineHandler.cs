using Common.Application;
using Common.Contracts.Ordering.V1;
using Ordering.Application.Orders;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.SetCartLine;

/// <summary>Takes a product nobody can order, which the view says of it, since a price may yet arrive (§6.6).</summary>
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
        ProductId product = new(command.ProductId);

        // The lock an order and an erasure take, so a cart changes before either or after it (ADR-137).
        await erasures.LockSubjectAsync(customer.Value, ct);

        DateTimeOffset now = clock.GetUtcNow();
        Cart? cart = await carts.GetAsync(customer, ct);
        if (cart is null)
        {
            cart = Cart.Open(customer, command.Currency, now);
            carts.Add(cart);
        }

        if (!cart.Holds(product) && cart.Lines.Count >= OrderLimits.MaxLines)
            return Result.Failure(OrderErrors.CartFull);

        cart.Set(product, command.Quantity, command.Currency, now);

        return Result.Success();
    }
}

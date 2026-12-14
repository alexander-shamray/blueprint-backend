using Common.Application;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.SetCartTerms;

/// <summary>Judges no code: the view says what the pricing step made of it, as it may change its mind (ADR-349).
/// </summary>
public sealed class SetCartTermsHandler(
    ICartRepository carts,
    IPersonalDataErasureRepository erasures,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<SetCartTermsCommand, Result>
{
    public async Task<Result> HandleAsync(SetCartTermsCommand command, CancellationToken ct)
    {
        CustomerId customer = new(currentUser.Id);
        await erasures.LockSubjectAsync(customer.Value, ct);   // ADR-137

        DateTimeOffset now = clock.GetUtcNow();
        Cart? cart = await carts.GetAsync(customer, ct);
        if (cart is null)
        {
            cart = Cart.Open(customer, command.Currency, now);
            carts.Add(cart);
        }

        cart.SetTerms(command.Currency, command.Codes ?? [], command.Destination, now);

        return Result.Success();
    }
}

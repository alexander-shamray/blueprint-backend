using Common.Application;
using Ordering.Application.Orders.Pricing;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.PlaceOrder;

/// <summary>§6.4's handler: thin, with every business rule in <see cref="Order"/>.</summary>
/// <remarks><see cref="ICurrentUser"/> is the only source of the subject, on an HTTP-only path (§11.4).</remarks>
public sealed class PlaceOrderHandler(
    IOrderRepository orders,
    PricedOrderContext pricing,
    IPricingStep step,
    IPersonalDataErasureRepository erasures,
    ICartRepository carts,
    ICurrentUser currentUser,
    IPriceHoldRules hold,
    TimeProvider clock)
    : ICommandHandler<PlaceOrderCommand, Result<Guid>>
{
    public async Task<Result<Guid>> HandleAsync(PlaceOrderCommand command, CancellationToken ct)
    {
        PricedOrder priced = pricing.Priced ?? throw new InvariantViolationException(
            $"{nameof(PlaceOrderCommand)} reached its handler unpriced; {nameof(PlaceOrderPricing)} prices it (§6.3).");

        if (!SubstitutionPolicies.TryParse(command.Substitution, out SubstitutionPolicy substitution))
        {
            throw new InvalidOperationException(
                "PlaceOrderCommand reached the handler with an unknown policy; the validator refuses that (§6.4).");
        }

        // Read in the unit that inserts the order, so a holder can tell an order placed after an erasure from the
        // one the erasure was for (ADR-099), and under the lock (ADR-137), so an erasure is read here or erases it.
        await erasures.LockSubjectAsync(currentUser.Id, ct);

        // Read under the lock every change to a cart takes, so it cannot move before this unit commits (ADR-349).
        Cart? cart = command.CartVersion is null ? null : await carts.GetAsync(new CustomerId(currentUser.Id), ct);
        if (command.CartVersion is { } version && cart?.IsAt(version, Lines(command.Items)) != true)
            return Result.Failure<Guid>(OrderErrors.CartChanged(cart?.Version ?? 0, command.Items, cart?.Lines ?? []));

        DateTimeOffset placedAt = clock.GetUtcNow();
        IReadOnlyList<Guid> erasedUnder = await erasures.RequestsErasingAsync(currentUser.Id, placedAt, ct);

        Result<Order> placed = priced.Place(
            new CustomerId(currentUser.Id),
            command.ShippingAddress.ToDomain(),
            erasedUnder,
            placedAt,
            substitution,
            hold.Current,
            command.PaymentChannel);
        if (placed.IsFailure)
            return Result.Failure<Guid>(placed.Error);

        // Only a figure above what the customer was shown: a lower one is a price that fell since (ADR-345).
        Order order = placed.Value;
        if (command.QuotedTotal < order.Total.Amount || command.QuotedUpperBound < order.AuthorisationAmount.Amount)
            return Result.Failure<Guid>(OrderErrors.TotalChanged(order.Total, order.AuthorisationAmount));

        // In this unit, so an order is never placed on a reservation already given back (ADR-352).
        if (priced.ReservedFor is { } reserved && !await step.KeepAsync(reserved, ct))
            return Result.Failure<Guid>(OrderErrors.PricingUnavailable);

        orders.Add(order);
        cart?.Empty(placedAt);

        // No metric here: a count inside the transaction is repeated by a replay; the projection records it (§13.3).
        return Result.Success(order.Id.Value);
    }

    /// <summary>One a product, as the cart and the order both keep them.</summary>
    private static IEnumerable<CartLine> Lines(IReadOnlyList<PlaceOrderItem> items) =>
        items
            .GroupBy(i => i.ProductId)
            .Select(g => new CartLine(new ProductId(g.Key), g.Sum(i => i.Quantity)));
}

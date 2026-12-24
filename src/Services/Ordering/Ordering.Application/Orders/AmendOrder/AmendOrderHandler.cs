using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Application.Orders.Packing;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.AmendOrder;

/// <summary>A packer's amendment, applied or put to the customer; <see cref="Order"/> owns the rules it can see, and
/// which of the two it is (ADR-319, ADR-335).</summary>
public sealed class AmendOrderHandler(
    IOrderRepository orders,
    IProductPriceReader prices,
    ICurrentUser currentUser,
    TimeProvider clock,
    OrderFulfilmentOptions fulfilment,
    OrderAmendmentOptions amendment,
    TaxOptions tax)
    : ICommandHandler<AmendOrderCommand, Result>
{
    public async Task<Result> HandleAsync(AmendOrderCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        // A repeat is answered before the claim is asked for, since the first may have been the claim's last act.
        if (order.Amendments.Contains(command.AmendmentId))
            return Result.Success();

        // MarkOrderPackedHandler's split: the confirmation is in flight, and §9.8's backoff waits for it.
        bool fromQueue = command.InitiatedBy is CommandOrigin.System;
        if (fromQueue && order.Status is OrderStatus.AwaitingStock or OrderStatus.AwaitingPayment)
            return Result.Failure(OrderErrors.NotConfirmed);

        // An order that has left Confirmed never returns to it, so this is a rule.
        if (order.Status is not OrderStatus.Confirmed)
            return Result.Failure(OrderErrors.NotAmendable);

        DateTimeOffset now = clock.GetUtcNow();
        if (!fromQueue && PackingClaim.Refuse(order, currentUser, now, fulfilment) is { } refusal)
            return Result.Failure(refusal);

        if (order.PendingProposal is not null)
            return Result.Failure(OrderErrors.ProposalOpen);

        Result<IReadOnlyList<OrderAddition>> added = await PriceAsync(order, command.Added ?? [], ct);
        if (added.IsFailure)
            return Result.Failure(added.Error);

        (OrderLineId Line, decimal Quantity)[] quantities =
            [.. command.Lines.Select(l => (new OrderLineId(l.LineId), Stated(l.Quantity)))];

        (OrderLineId Line, LocationId To)[] moves =
        [
            .. command.Lines
                .Where(l => l.LocationId is not null)
                .Select(l => (new OrderLineId(l.LineId), new LocationId(l.LocationId!.Value)))
        ];

        // Past its bound a line is asked for anew, so it is held to what an order is placed within (ADR-045).
        if (quantities.Any(q =>
            q.Quantity > OrderLimits.MaxQuantity &&
            order.Lines.Any(l => l.Id == q.Line && !l.Covers(q.Quantity))))
        {
            return Result.Failure(OrderErrors.AmendmentRefused(MoreThanAnOrderTakes));
        }

        try
        {
            if (order.NeedsConsent(quantities, added.Value))
            {
                order.Propose(
                    command.AmendmentId,
                    quantities,
                    now,
                    amendment.ConsentTimeout,
                    added.Value,
                    amendment.SupplementaryPayments,
                    moves);

                // The amount held no longer bounds the total, so the column does, as at placement (ADR-379).
                if (order.PendingProposal!.Total >= OrderAmounts.Ceiling)
                    return Result.Failure(OrderErrors.TotalBeyondCeiling);
            }
            else
            {
                order.Amend(command.AmendmentId, quantities, now, added.Value, moves);
            }

            // The packer is still at work, so the claim runs on from here (ADR-330).
            if (!fromQueue)
                order.StartPacking(new PackerId(currentUser.Id), now, fulfilment.ClaimTimeout);
        }
        catch (DomainException e)
        {
            return Result.Failure(OrderErrors.AmendmentRefused(e.Message));
        }

        return Result.Success();
    }

    /// <summary>What the order cannot see of a product it does not hold: its price and tax now, its step, and the
    /// bounds an order is placed within (ADR-334).</summary>
    private async Task<Result<IReadOnlyList<OrderAddition>>> PriceAsync(
        Order order,
        IReadOnlyList<AddedProduct> added,
        CancellationToken ct)
    {
        if (added.Count == 0)
            return Result.Success<IReadOnlyList<OrderAddition>>([]);

        // Every line counts, one at zero too, since each still travels on the order's events.
        if (order.Lines.Count + added.Count > OrderLimits.MaxLines)
            return Refused(OrderErrors.AmendmentRefused(
                $"An order cannot contain more than {OrderLimits.MaxLines} items."));
        if (added.Any(a => Stated(a.Quantity) > OrderLimits.MaxQuantity))
            return Refused(OrderErrors.AmendmentRefused(MoreThanAnOrderTakes));

        ProductId[] productIds = [.. added.Select(a => new ProductId(a.ProductId)).Distinct()];
        IReadOnlyDictionary<ProductId, PricedProduct> priceList =
            await prices.GetAsync(productIds, order.Total.Currency, ct);

        ProductId[] missing = [.. productIds.Where(id => !priceList.ContainsKey(id))];
        if (missing.Length > 0)
            return Refused(OrderErrors.ProductsUnavailable(missing));

        OrderAddition[] priced =
        [
            .. added.Select(a =>
            {
                var id = new ProductId(a.ProductId);
                OrderLineId? replaces = a.ReplacesLineId is { } line ? new OrderLineId(line) : null;

                return new OrderAddition(
                    id,
                    priceList[id].Unit,
                    Stated(a.Quantity),
                    priceList[id].UnitPrice,
                    replaces,
                    priceList[id].Name,
                    tax.RateFor(priceList[id].TaxCategory),
                    a.LocationId is { } location ? new LocationId(location) : null);
            })
        ];

        // A price net of tax on an order whose prices include it is charged short (ADR-337).
        if (order.PricesIncludeTax != tax.PricesIncludeTax && priced.Any(a => a.Tax is { Rate: > 0m }))
        {
            return Refused(OrderErrors.AmendmentRefused(
                "The order was priced before the deployment changed whether its prices include tax."));
        }

        ProductId[] offStep =
        [
            .. priced
                .Where(a => a.Quantity % priceList[a.Product].QuantityStep != 0)
                .Select(a => a.Product)
                .Distinct()
        ];
        if (offStep.Length > 0)
            return Refused(OrderErrors.QuantitiesOffStep(offStep));

        // PlaceOrder's rule: a priced fraction that rounds to nothing would be sold for nothing (ADR-311).
        // A quantity that is not positive is left to the order's refusal, since money takes no negative one.
        ProductId[] costless =
        [
            .. priced
                .Where(a => a.Quantity > 0 && a.UnitPrice.Amount > 0 && (a.UnitPrice * a.Quantity).Amount == 0)
                .Select(a => a.Product)
                .Distinct()
        ];
        if (costless.Length > 0)
            return Refused(OrderErrors.QuantitiesBelowMinorUnit(costless));

        return Result.Success<IReadOnlyList<OrderAddition>>(priced);

        static Result<IReadOnlyList<OrderAddition>> Refused(Error error) =>
            Result.Failure<IReadOnlyList<OrderAddition>>(error);
    }

    private static readonly string MoreThanAnOrderTakes =
        $"An order cannot contain more than {OrderLimits.MaxQuantity} of one product.";

    private static decimal Stated(decimal? quantity) =>
        quantity ??
        throw new InvalidOperationException(
            "AmendOrderCommand reached the handler with a line of no quantity; the validator refuses that (§6.4).");
}

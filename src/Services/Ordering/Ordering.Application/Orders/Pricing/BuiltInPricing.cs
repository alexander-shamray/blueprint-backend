using Common.Application;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Pricing;

/// <summary>One flat delivery charge a currency, waived above a threshold, and no code known (ADR-345).</summary>
public sealed class BuiltInPricing(PricingOptions options) : IPricingStep
{
    public Task<Result<PricingAnswer>> QuoteAsync(PricingRequest request, CancellationToken ct) =>
        Task.FromResult(Answer(request));

    private Result<PricingAnswer> Answer(PricingRequest request)
    {
        if (request.Codes.Count > 0)
            return Result.Failure<PricingAnswer>(OrderErrors.CodeUnknown(request.Codes[0]));

        DeliveryPricingOptions delivery = options.Delivery;
        if (delivery.Charges.Count == 0)
            return Result.Success(new PricingAnswer([], []));

        // Delivered for nothing is for the deployment to say, not for a currency it forgot.
        if (!delivery.Charges.TryGetValue(request.Subtotal.Currency, out DeliveryCharge? charge))
            return Result.Failure<PricingAnswer>(OrderErrors.DeliveryUnpriced);

        Money amount = Money.Of(charge.Amount ?? 0m, request.Subtotal.Currency);
        return Result.Success(
            amount.Amount == 0m || request.Subtotal.Amount > charge.WaivedAbove
                ? new PricingAnswer([], [])
                : new PricingAnswer([new PricedCharge(ChargeKind.Delivery, amount, delivery.TaxCategory)], []));
    }
}

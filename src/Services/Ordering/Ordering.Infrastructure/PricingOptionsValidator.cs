using Common.Domain;
using Microsoft.Extensions.Options;
using Ordering.Application;
using Ordering.Application.Orders;
using Ordering.Application.Orders.Pricing;

namespace Ordering.Infrastructure;

/// <summary>Refuses at start a charge no order could bear or be taxed on, naming the key (ADR-345).</summary>
internal sealed class PricingOptionsValidator(IOptions<OrderingJurisdictionOptions> jurisdiction)
    : IValidateOptions<PricingOptions>
{
    private const string Delivery = $"{PricingOptions.SectionName}:{nameof(PricingOptions.Delivery)}";

    public ValidateOptionsResult Validate(string? name, PricingOptions options)
    {
        List<string> failures = [];
        if (!Enum.IsDefined(options.Mode))
            failures.Add($"{PricingOptions.SectionName}:{nameof(PricingOptions.Mode)} is not a mode.");

        // Two owners of one charge, of which the customer would pay the service's alone (ADR-347).
        DeliveryPricingOptions builtIn = options.Delivery;
        if (options.Mode is PricingMode.External && (builtIn.Charges.Count > 0 || builtIn.TaxCategory is not null))
            failures.Add($"{Delivery} is the built-in rule's; an external pricing service states its own charges.");

        foreach (var (currency, charge) in options.Delivery.Charges)
        {
            string key = $"{Delivery}:{nameof(DeliveryPricingOptions.Charges)}:{currency}";
            // Upper case alone, as Money spells it, or the charge would be found for no order.
            if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
                failures.Add($"{key} is not a currency: three upper-case letters.");
            else if (charge.Amount is null || !IsMoney(charge.Amount.Value, currency))
                failures.Add($"{key}:{nameof(DeliveryCharge.Amount)} must be an amount of {currency}, zero or more.");
            else if (charge.WaivedAbove is { } limit && !IsMoney(limit, currency))
                failures.Add($"{key}:{nameof(DeliveryCharge.WaivedAbove)} must be an amount of {currency}.");
        }

        // Unlike a product's, this name is the deployment's own, so one its table lacks is a mistake to stop on.
        RequireRated(options.Delivery.TaxCategory, $"{Delivery}:{nameof(DeliveryPricingOptions.TaxCategory)}");
        RequireRated(options.TipTaxCategory, $"{PricingOptions.SectionName}:{nameof(PricingOptions.TipTaxCategory)}");

        return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;

        void RequireRated(string? category, string key)
        {
            if (category is not null && !jurisdiction.Value.Tax.Rates.ContainsKey(category))
                failures.Add($"{key} must name a category {OrderingJurisdictionOptions.SectionName}:Tax gives a rate.");
        }
    }

    /// <summary>Whole minor units below the ceiling, so what the deployment wrote is what is charged.</summary>
    private static bool IsMoney(decimal amount, string currency) =>
        amount is >= 0m
        && amount < OrderAmounts.Ceiling
        && decimal.Round(amount, CurrencyMinorUnits.Of(currency)) == amount;
}

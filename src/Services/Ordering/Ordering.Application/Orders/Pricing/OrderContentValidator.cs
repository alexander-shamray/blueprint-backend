using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using FluentValidation;
using Ordering.Domain.Common;

namespace Ordering.Application.Orders.Pricing;

/// <summary>§6.4's rules over an order's content, its shape only; the order's own rules are <c>Order</c>'s (§5.7).
/// </summary>
public abstract class OrderContentValidator<TContent> : AbstractValidator<TContent>
    where TContent : class, IOrderContent
{
    /// <summary>More than a checkout has room for, and a bound on what a pricing step is handed.</summary>
    public const int MaxCodes = 10;

    public const int CodeMaxLength = 50;

    protected OrderContentValidator()
    {
        // NotEmpty first, since Matches skips null; \z, not $, which matches before a trailing newline (§6.4).
        RuleFor(x => x.Currency).NotEmpty().Matches(@"^[A-Za-z]{3}\z");
        // OrderLimits' bounds, which Web.Bff's quote shares (ADR-045).
        RuleFor(x => x.Items).NotEmpty();
        this.RuleForList(
            x => x.Items,
            OrderLimits.MaxLines,
            $"An order cannot contain more than {OrderLimits.MaxLines} items.",
            each: items => items.ChildRules(item =>
            {
                item.RuleFor(i => i.ProductId).NotEmpty();
                item.RuleFor(i => i.LocationId).NotEqual(Guid.Empty);

                // Above zero, not one: the smallest quantity is the product's step, which the pricer judges (ADR-311).
                item
                    .RuleFor(i => i.Quantity)
                    .GreaterThan(0m)
                    .LessThanOrEqualTo(OrderLimits.MaxQuantity);
            }),
            whole: () =>
            {
                RuleFor(x => x.Items)
                    .Must(items => items.All(item => item is not null))
                    .WithMessage("An order cannot contain a null item.");

                // Again over the merged quantity, since Order.AddLine merges a repeated product (ADR-045). Only over
                // lines in bounds, as a decimal Sum throws past its range (§6.4).
                RuleFor(x => x.Items)
                    .Must(items => items
                        .GroupBy(i => i.ProductId)
                        .All(product => product.Sum(i => i.Quantity) <= OrderLimits.MaxQuantity))
                    .WithMessage($"An order cannot contain more than {OrderLimits.MaxQuantity} of one product.")
                    .When(x => x.Items
                        .All(i => i is not null && i.Quantity > 0 && i.Quantity <= OrderLimits.MaxQuantity));

                // Order.AddLine refuses it too, but as a fault: a repeated product is one line, from one place
                // (ADR-358).
                RuleFor(x => x.Items)
                    .Must(items => items
                        .GroupBy(i => i.ProductId)
                        .All(product => product.Select(i => i.LocationId).Distinct().Count() == 1))
                    .WithMessage("An order takes a product from one location.")
                    .When(x => x.Items.All(i => i is not null));
            });

        // The address as a whole first, or a null member would produce a failure for each of its parts.
        RuleFor(x => x.ShippingAddress).NotNull();
        When(
            x => x.ShippingAddress is not null,
            () =>
            {
                RuleFor(x => x.ShippingAddress.Line1).NotEmpty().MaximumLength(200).Must(CustomerText.IsVisible);
                RuleFor(x => x.ShippingAddress.Line2).MaximumLength(200).Must(CustomerText.IsVisible);
                RuleFor(x => x.ShippingAddress.City).NotEmpty().MaximumLength(100).Must(CustomerText.IsVisible);
                RuleFor(x => x.ShippingAddress.PostalCode).NotEmpty().MaximumLength(20).Must(CustomerText.IsVisible);

                RuleFor(x => x.ShippingAddress.Country).NotEmpty().Matches(@"^[A-Za-z]{2}\z");

                // Each detail optional, on the BFF's rules for a saved one, so a saved address prefills (ADR-286).
                RuleFor(x => x.ShippingAddress.Apartment)
                    .MaximumLength(DeliveryDetails.UnitMaxLength)
                    .Must(CustomerText.IsVisible);
                RuleFor(x => x.ShippingAddress.Entrance)
                    .MaximumLength(DeliveryDetails.UnitMaxLength)
                    .Must(CustomerText.IsVisible);
                RuleFor(x => x.ShippingAddress.Floor)
                    .MaximumLength(DeliveryDetails.UnitMaxLength)
                    .Must(CustomerText.IsVisible);
                RuleFor(x => x.ShippingAddress.EntryCode)
                    .MaximumLength(DeliveryDetails.EntryCodeMaxLength)
                    .Must(CustomerText.IsVisible);
                RuleFor(x => x.ShippingAddress.CourierComment)
                    .MaximumLength(DeliveryDetails.CourierCommentMaxLength)
                    .Must(CustomerText.IsVisible);

                // Must, not InclusiveBetween, whose message repeats the value.
                RuleFor(x => x.ShippingAddress.Latitude)
                    .Must(degrees => degrees is null || Math.Abs(degrees.Value) <= DeliveryDetails.MaxLatitude)
                    .WithMessage("A latitude is between -90 and 90 degrees.");
                RuleFor(x => x.ShippingAddress.Longitude)
                    .Must(degrees => degrees is null || Math.Abs(degrees.Value) <= DeliveryDetails.MaxLongitude)
                    .WithMessage("A longitude is between -180 and 180 degrees.")
                    .Must((content, degrees) => degrees.HasValue == content.ShippingAddress.Latitude.HasValue)
                    .WithMessage("A latitude and a longitude are sent together or not at all.");
            });

        this.RuleForList(
            x => x.Codes,
            MaxCodes,
            $"An order cannot carry more than {MaxCodes} codes.",
            each: code => code.NotEmpty().MaximumLength(CodeMaxLength).Must(CustomerText.IsVisible));

        // Refused rather than rounded: the customer is charged the tip they typed or is asked again (ADR-067).
        RuleFor(x => x.Tip)
            .GreaterThanOrEqualTo(0m)
            .LessThan(OrderAmounts.Ceiling)
            .Must((content, tip) => tip is null || content.Currency is null
                || decimal.Round(tip.Value, CurrencyMinorUnits.Of(content.Currency)) == tip.Value)
            .WithMessage("A tip is in whole minor units of the currency.");
    }
}

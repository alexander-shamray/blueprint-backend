using FluentValidation;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.Pricing;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts;

/// <summary>What a cart's price turns on beside its lines, whichever kind of cart it is (ADR-350).</summary>
public interface ICartTermsChange
{
    string Currency { get; }

    IReadOnlyList<string>? Codes { get; }

    CartDestination? Destination { get; }
}

/// <summary>The order's own rules over the same members, so a cart holds nothing an order would refuse (§6.4).
/// </summary>
public abstract class CartTermsChangeValidator<TChange> : AbstractValidator<TChange>
    where TChange : class, ICartTermsChange
{
    protected CartTermsChangeValidator()
    {
        RuleFor(x => x.Currency).NotEmpty().Matches(@"^[A-Za-z]{3}\z");

        RuleFor(x => x.Codes)
            .Must(codes => codes is null || codes.Count <= PlaceOrderValidator.MaxCodes)
            .WithMessage($"A cart cannot carry more than {PlaceOrderValidator.MaxCodes} codes.");
        RuleForEach(x => x.Codes)
            .NotEmpty()
            .MaximumLength(PlaceOrderValidator.CodeMaxLength)
            .Must(CustomerText.IsVisible);

        When(
            x => x.Destination is not null,
            () =>
            {
                RuleFor(x => x.Destination!.PostalCode).NotEmpty().MaximumLength(20).Must(CustomerText.IsVisible);
                RuleFor(x => x.Destination!.City).NotEmpty().MaximumLength(100).Must(CustomerText.IsVisible);
                RuleFor(x => x.Destination!.Country).NotEmpty().Matches(@"^[A-Za-z]{2}\z");
            });
    }
}

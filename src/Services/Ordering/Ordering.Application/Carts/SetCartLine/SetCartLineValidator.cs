using Common.Contracts.Ordering.V1;
using FluentValidation;

namespace Ordering.Application.Carts.SetCartLine;

/// <summary>The bounds an order's line has, so a cart holds none that no order could (ADR-045).</summary>
public sealed class SetCartLineValidator : AbstractValidator<SetCartLineCommand>
{
    public SetCartLineValidator()
    {
        RuleFor(x => x.ProductId).NotEmpty();
        RuleFor(x => x.Quantity).GreaterThan(0m).LessThanOrEqualTo(OrderLimits.MaxQuantity);
        RuleFor(x => x.Currency).NotEmpty().Matches(@"^[A-Za-z]{3}\z");
    }
}

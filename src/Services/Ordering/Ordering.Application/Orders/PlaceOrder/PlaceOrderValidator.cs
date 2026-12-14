using FluentValidation;
using Ordering.Application.Orders.Pricing;

namespace Ordering.Application.Orders.PlaceOrder;

/// <summary>§6.4's validator: the order's content, the command's key and the substitution policy.</summary>
public sealed class PlaceOrderValidator : OrderContentValidator<PlaceOrderCommand>
{
    public PlaceOrderValidator()
    {
        // Guid.Empty would be one key for all of a caller's requests (§8.5); validation runs before any claim (§6.3).
        RuleFor(x => x.CommandId).NotEmpty();
        // A code, so an unknown one is a 400 naming the field; none at all is the default policy (ADR-334).
        RuleFor(x => x.Substitution)
            .Must(code => SubstitutionPolicies.TryParse(code, out _))
            .WithMessage("Not a known substitution policy.");
        // Zero is the version of no cart at all, which no order is placed from (ADR-349).
        RuleFor(x => x.CartVersion).GreaterThan(0);
    }
}

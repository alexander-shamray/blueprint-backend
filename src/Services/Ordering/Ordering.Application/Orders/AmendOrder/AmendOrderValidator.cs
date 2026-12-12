using FluentValidation;

namespace Ordering.Application.Orders.AmendOrder;

/// <summary>The request's shape only; every rule of the amendment is <c>Order.Amend</c>'s (§5.7, ADR-319).</summary>
public sealed class AmendOrderValidator : AbstractValidator<AmendOrderCommand>
{
    public AmendOrderValidator()
    {
        // Guid.Empty would be one amendment for every sender that left it out, and the second would change nothing.
        RuleFor(x => x.AmendmentId).NotEmpty();
        // No NotEmpty: an amendment that names no line changes none and is no fault (ADR-319).
        RuleFor(x => x.Lines)
            .Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(lines => lines.All(line => line is not null))
            .WithMessage("An amendment cannot contain a null line.");
        RuleForEach(x => x.Lines).ChildRules(line => line.RuleFor(l => l.Quantity).NotNull());
    }
}

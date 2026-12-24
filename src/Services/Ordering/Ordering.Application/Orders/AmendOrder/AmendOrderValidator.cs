using FluentValidation;

namespace Ordering.Application.Orders.AmendOrder;

/// <summary>The request's shape only; its rules are <see cref="AmendOrderHandler"/>'s and the order's (§5.7).</summary>
public sealed class AmendOrderValidator : AbstractValidator<AmendOrderCommand>
{
    public AmendOrderValidator()
    {
        // Guid.Empty would be one amendment for every sender that left it out, and the second would change nothing.
        RuleFor(x => x.AmendmentId).NotEmpty();
        // No NotEmpty: an amendment that names no line is no fault, and may only add (ADR-319, ADR-334).
        RuleFor(x => x.Lines)
            .Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(lines => lines.All(line => line is not null))
            .WithMessage("An amendment cannot contain a null line.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.Quantity).NotNull();
            line.RuleFor(l => l.LocationId).NotEqual(Guid.Empty);
        });
        RuleFor(x => x.Added)
            .Must(added => added is null || added.All(product => product is not null))
            .WithMessage("An amendment cannot contain a null product.");
        RuleForEach(x => x.Added).ChildRules(product => product.RuleFor(p => p.Quantity).NotNull());
    }
}

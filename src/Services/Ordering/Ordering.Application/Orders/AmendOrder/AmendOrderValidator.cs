using Common.Application;
using Common.Contracts.Ordering.V1;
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
        RuleFor(x => x.Lines).NotNull();
        this.RuleForList(
            x => x.Lines,
            OrderLimits.MaxLines,
            $"An amendment cannot contain more than {OrderLimits.MaxLines} lines.",
            each: lines => lines.ChildRules(line =>
            {
                line.RuleFor(l => l.Quantity).NotNull();
                line.RuleFor(l => l.LocationId).NotEqual(Guid.Empty);
            }),
            whole: () => RuleFor(x => x.Lines)
                .Must(lines => lines.All(line => line is not null))
                .WithMessage("An amendment cannot contain a null line."));
        this.RuleForList(
            x => x.Added,
            OrderLimits.MaxLines,
            $"An amendment cannot add more than {OrderLimits.MaxLines} products.",
            each: products => products.ChildRules(product => product.RuleFor(p => p.Quantity).NotNull()),
            whole: () => RuleFor(x => x.Added)
                .Must(added => added!.All(product => product is not null))
                .WithMessage("An amendment cannot contain a null product."));
    }
}

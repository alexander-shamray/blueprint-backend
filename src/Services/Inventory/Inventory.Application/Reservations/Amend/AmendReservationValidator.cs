using Common.Application;
using Common.Contracts.Ordering.V1;
using FluentValidation;

namespace Inventory.Application.Reservations.Amend;

/// <summary>Ordering's contract bounds, as for a reserve, but zero passes: ADR-320 says what it moves.</summary>
/// <remarks>No ceiling: a line may be packed to its upper bound, which passes the placement's (ADR-319).</remarks>
public sealed class AmendReservationValidator : AbstractValidator<AmendReservationCommand>
{
    public AmendReservationValidator()
    {
        RuleFor(c => c.OrderId).NotEmpty();
        RuleFor(c => c.Revision).GreaterThan(0);
        RuleFor(c => c.Lines).NotEmpty();
        this.RuleForList(
            c => c.Lines,
            OrderLimits.MaxLines,
            "More lines than an order can carry.",
            each: lines => lines.ChildRules(line =>
            {
                line.RuleFor(l => l.Quantity).GreaterThanOrEqualTo(0m);
            }),
            whole: () => RuleFor(c => c.Lines)
                .Must(lines => lines.Select(l => l.ProductId).Distinct().Count() == lines.Count)
                .WithMessage("A product appears at most once."));
    }
}

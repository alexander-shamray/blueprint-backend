using Common.Application;
using Common.Contracts.Ordering.V1;
using FluentValidation;

namespace Inventory.Application.Reservations.ReserveStock;

/// <summary>Ordering's contract bounds: the saga built this from a valid order, so a violation is its bug.</summary>
public sealed class ReserveStockValidator : AbstractValidator<ReserveStockCommand>
{
    public ReserveStockValidator()
    {
        RuleFor(c => c.OrderId).NotEmpty();
        RuleFor(c => c.Lines).NotEmpty();
        this.RuleForList(
            c => c.Lines,
            OrderLimits.MaxLines,
            "More lines than an order can carry.",
            each: lines => lines.ChildRules(line =>
            {
                // Above zero rather than one: a measured product's step is a fraction (ADR-311).
                line
                    .RuleFor(l => l.Quantity)
                    .GreaterThan(0m)
                    .LessThanOrEqualTo(OrderLimits.MaxQuantity);
                line
                    .RuleFor(l => l.LocationId)
                    .Must(location => location is null || location.Value.Value != Guid.Empty)
                    .WithMessage("A named location has an identifier.");
            }),
            whole: () => RuleFor(c => c.Lines)
                .Must(lines => lines.Select(l => l.ProductId).Distinct().Count() == lines.Count)
                .WithMessage("A product appears at most once."));
    }
}

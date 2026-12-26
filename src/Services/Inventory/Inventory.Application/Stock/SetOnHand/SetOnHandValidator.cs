using Common.Domain;
using FluentValidation;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock.SetOnHand;

public sealed class SetOnHandValidator : AbstractValidator<SetOnHandCommand>
{
    public SetOnHandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        // The column would round a finer count without a word (ADR-282) and overflows past its own size.
        RuleFor(c => c.OnHand)
            .NotNull()
            .InclusiveBetween(0, StockBatch.MaxOnHand)
            .Must(count => count is not { } c || decimal.Round(c, UnitsOfMeasure.MaxDecimalPlaces) == c)
            .WithMessage($"'{{PropertyName}}' must have at most {UnitsOfMeasure.MaxDecimalPlaces} decimal places.");
        RuleFor(c => c.LocationId).NotEqual(Guid.Empty);
    }
}

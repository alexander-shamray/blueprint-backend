using FluentValidation;
using Inventory.Domain.Locations;

namespace Inventory.Application.Locations.SetStockSource;

public sealed class SetStockSourceValidator : AbstractValidator<SetStockSourceCommand>
{
    public SetStockSourceValidator()
    {
        RuleFor(x => x.LocationId).NotEmpty();

        // A name, matched exactly: Enum.TryParse would take a number or any casing too.
        RuleFor(x => x.StockSource)
            .NotEmpty()
            .Must(value => value is null || Enum.IsDefined(typeof(StockSource), value))
            .WithMessage($"'{{PropertyName}}' must be one of: {string.Join(", ", Enum.GetNames<StockSource>())}.");
    }
}

using FluentValidation;

namespace Inventory.Application.Locations.RenameLocation;

public sealed class RenameLocationValidator : AbstractValidator<RenameLocationCommand>
{
    public RenameLocationValidator()
    {
        RuleFor(x => x.LocationId).NotEmpty();
        LocationRules.Name(this, x => x.Name);
    }
}

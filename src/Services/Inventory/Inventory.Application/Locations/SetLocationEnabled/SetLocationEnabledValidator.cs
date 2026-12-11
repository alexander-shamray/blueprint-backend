using FluentValidation;

namespace Inventory.Application.Locations.SetLocationEnabled;

public sealed class SetLocationEnabledValidator : AbstractValidator<SetLocationEnabledCommand>
{
    public SetLocationEnabledValidator()
    {
        RuleFor(x => x.LocationId).NotEmpty();
        RuleFor(x => x.Enabled).NotNull();
    }
}

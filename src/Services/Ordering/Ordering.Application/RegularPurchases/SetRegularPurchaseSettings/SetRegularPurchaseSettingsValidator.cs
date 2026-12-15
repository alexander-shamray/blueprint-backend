using FluentValidation;

namespace Ordering.Application.RegularPurchases.SetRegularPurchaseSettings;

public sealed class SetRegularPurchaseSettingsValidator : AbstractValidator<SetRegularPurchaseSettingsCommand>
{
    public SetRegularPurchaseSettingsValidator()
    {
        RuleFor(x => x.Recorded).NotNull();
    }
}

using FluentValidation;

namespace Ordering.Application.Carts.Sharing.SettleDifference;

public sealed class SettleDifferenceValidator : AbstractValidator<SettleDifferenceCommand>
{
    public SettleDifferenceValidator()
    {
        RuleFor(x => x.Apply).NotNull();
    }
}

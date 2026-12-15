using FluentValidation;

namespace Ordering.Application.Carts.AddRunningOut;

public sealed class AddRunningOutValidator : AbstractValidator<AddRunningOutCommand>
{
    public AddRunningOutValidator()
    {
        RuleFor(x => x.Currency).NotEmpty().Matches(@"^[A-Za-z]{3}\z");
    }
}

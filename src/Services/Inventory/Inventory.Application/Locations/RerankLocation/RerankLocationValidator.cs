using FluentValidation;

namespace Inventory.Application.Locations.RerankLocation;

public sealed class RerankLocationValidator : AbstractValidator<RerankLocationCommand>
{
    public RerankLocationValidator()
    {
        RuleFor(x => x.LocationId).NotEmpty();
        LocationRules.Rank(this, x => x.Rank);
    }
}

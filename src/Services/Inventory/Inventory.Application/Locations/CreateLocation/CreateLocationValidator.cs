using FluentValidation;

namespace Inventory.Application.Locations.CreateLocation;

/// <summary>The user-input half of the boundary, a field-keyed 400 before any handler runs (§6.3, §10.5).</summary>
public sealed class CreateLocationValidator : AbstractValidator<CreateLocationCommand>
{
    public CreateLocationValidator()
    {
        // Guid.Empty would be one key for all of a caller's requests (§8.5); validation runs before a claim (§6.3).
        RuleFor(x => x.CommandId).NotEmpty();

        LocationRules.Code(this, x => x.Code);
        LocationRules.Name(this, x => x.Name);
        LocationRules.Rank(this, x => x.Rank);
    }
}

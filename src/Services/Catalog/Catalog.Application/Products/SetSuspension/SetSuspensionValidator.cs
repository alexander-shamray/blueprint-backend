using FluentValidation;

namespace Catalog.Application.Products.SetSuspension;

/// <summary>The user-input half of the boundary, a field-keyed 400 before any handler runs (§6.3, §10.5).</summary>
public sealed class SetSuspensionValidator : AbstractValidator<SetSuspensionCommand>
{
    public SetSuspensionValidator()
    {
        // Guid.Empty would be one key for all of a caller's requests (§8.5); validation runs before a claim (§6.3).
        RuleFor(x => x.CommandId).NotEmpty();
        RuleFor(x => x.ProductId).NotEmpty();
        RuleFor(x => x.Side).IsInEnum();

        // Null, so `{}` is a 400 rather than a bound false that lifts a suspension.
        RuleFor(x => x.Suspended).NotNull();
    }
}

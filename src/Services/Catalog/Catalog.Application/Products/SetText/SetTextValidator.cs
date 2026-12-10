using Catalog.Application.Products.PublishProduct;
using FluentValidation;

namespace Catalog.Application.Products.SetText;

/// <summary>The user-input half of the boundary, publication's text rules (§6.3, §10.5).</summary>
public sealed class SetTextValidator : AbstractValidator<SetTextCommand>
{
    public SetTextValidator()
    {
        // Guid.Empty would be one key for all of a caller's requests (§8.5); validation runs before a claim (§6.3).
        RuleFor(x => x.CommandId).NotEmpty();
        RuleFor(x => x.ProductId).NotEmpty();
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(PublishProductValidator.MaxNameLength)
            .Must(PublishProductValidator.BeVisibleText)
            .WithMessage("'{PropertyName}' must not contain control, format, line-break or broken characters.");

        LocalisationRules.Description(this, x => x.Description);
        RuleFor(x => x.Localisations).NotNull();
        LocalisationRules.Localisations(this, x => x.Localisations);
    }
}

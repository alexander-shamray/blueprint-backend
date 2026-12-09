using Catalog.Application.Products.PublishProduct;
using FluentValidation;

namespace Catalog.Application.Products.DraftProduct;

/// <summary>The user-input half of the boundary, a field-keyed 400 before any handler runs (§6.3, §10.5).</summary>
public sealed class DraftProductValidator : AbstractValidator<DraftProductCommand>
{
    public DraftProductValidator()
    {
        // Guid.Empty would be one key for all of a caller's requests (§8.5); validation runs before a claim (§6.3).
        RuleFor(x => x.CommandId).NotEmpty();

        // The published product's name rules, since a draft's name is the one it is published under.
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(PublishProductValidator.MaxNameLength)
            .Must(PublishProductValidator.BeVisibleText)
            .WithMessage("'{PropertyName}' must not contain control, format, line-break or broken characters.");

        // No price at all, or a whole one: half of one would be a 500 at Money.Of.
        When(
            x => x.Amount is not null || x.Currency is not null,
            () => PriceRules.Price(this, x => x.Amount, x => x.Currency!));
    }
}

using Catalog.Application.Products;
using Catalog.Domain.Categories;
using FluentValidation;

namespace Catalog.Application.Categories.LocaliseCategory;

/// <summary>The user-input half of the boundary, a product's localisation rules (§6.3, §10.5).</summary>
public sealed class LocaliseCategoryValidator : AbstractValidator<LocaliseCategoryCommand>
{
    public LocaliseCategoryValidator()
    {
        // Guid.Empty would be one key for all of a caller's requests (§8.5); validation runs before a claim (§6.3).
        RuleFor(x => x.CommandId).NotEmpty();
        RuleFor(x => x.CategoryId).NotEmpty();
        RuleFor(x => x.Localisations).NotNull();
        LocalisationRules.Localisations(
            this,
            x => x.Localisations,
            l => l.Locale,
            l => l.Name,
            Category.MaxLocalisations,
            Category.MaxNameLength);
    }
}

using Catalog.Application.Products.PublishProduct;
using Catalog.Domain.Categories;
using FluentValidation;

namespace Catalog.Application.Categories.CreateCategory;

/// <summary>The user-input half of the boundary, a field-keyed 400 before any handler runs (§6.3, §10.5).</summary>
public sealed class CreateCategoryValidator : AbstractValidator<CreateCategoryCommand>
{
    public CreateCategoryValidator()
    {
        // Guid.Empty would be one key for all of a caller's requests (§8.5); validation runs before a claim (§6.3).
        RuleFor(x => x.CommandId).NotEmpty();

        // A name a buyer reads, held to a product name's rules (ADR-085).
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(Category.MaxNameLength)
            .Must(PublishProductValidator.BeVisibleText)
            .WithMessage("'{PropertyName}' must not contain control, format, line-break or broken characters.");

        RuleFor(x => x.ParentId).NotEqual(Guid.Empty);
    }
}

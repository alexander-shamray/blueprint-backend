using Catalog.Application.Products;
using FluentValidation;

namespace Catalog.Application.Categories.GetCategories;

/// <summary>ADR-377's bound on the locale, §10.5's field-keyed 400 before the handler reads.</summary>
public sealed class GetCategoriesValidator : AbstractValidator<GetCategoriesQuery>
{
    public GetCategoriesValidator()
    {
        LocalisationRules.AskedLocale(this, x => x.Locale);
    }
}

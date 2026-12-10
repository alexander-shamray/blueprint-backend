using Catalog.Application.Products.GetProducts;
using FluentValidation;

namespace Catalog.Application.Products.GetProductSuggestions;

/// <summary>The listing's bound on what one search spells (ADR-306), §10.5's field-keyed 400 before the read.</summary>
public sealed class GetProductSuggestionsValidator : AbstractValidator<GetProductSuggestionsQuery>
{
    public GetProductSuggestionsValidator() => RuleFor(x => x.Q).MaximumLength(GetProductsValidator.MaxSearchLength);
}

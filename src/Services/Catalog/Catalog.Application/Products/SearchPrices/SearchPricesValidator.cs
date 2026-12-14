using Catalog.Application.Products.GetProducts;
using FluentValidation;

namespace Catalog.Application.Products.SearchPrices;

/// <summary>The listing's bound on a search (ADR-073) and the pricing hop's on a currency.</summary>
public sealed class SearchPricesValidator : AbstractValidator<SearchPricesQuery>
{
    public SearchPricesValidator()
    {
        RuleFor(x => x.Search).NotEmpty().MaximumLength(GetProductsValidator.MaxSearchLength);

        // PublishProductValidator's currency rule, for its reasons.
        RuleFor(x => x.Currency).NotEmpty().Matches(@"^[A-Za-z]{3}\z");
    }
}

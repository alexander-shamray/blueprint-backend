using FluentValidation;

namespace Catalog.Application.Products.GetBoundProduct;

/// <summary>A malformed identifier is a 400, where no product could have it (§10.5).</summary>
public sealed class GetBoundProductValidator : AbstractValidator<GetBoundProductQuery>
{
    public GetBoundProductValidator()
    {
        RuleFor(q => q.SellerId).NotEmpty();
        RuleFor(q => q.ExternalId).NotEmpty();
        IdentifierRules.ExternalId(this, q => q.ExternalId);
    }
}

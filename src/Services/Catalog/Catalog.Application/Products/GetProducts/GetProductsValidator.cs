using Catalog.Application.Products.PublishProduct;
using FluentValidation;

namespace Catalog.Application.Products.GetProducts;

/// <summary>The listing's bounds (ADR-073, ADR-298, ADR-377), §10.5's field-keyed 400 before a read.</summary>
public sealed class GetProductsValidator : AbstractValidator<GetProductsQuery>
{
    /// <summary>A published name's own ceiling, which bounds what one search spells (ADR-306).</summary>
    public const int MaxSearchLength = PublishProductValidator.MaxNameLength;

    public GetProductsValidator()
    {
        RuleFor(x => x.Q).MaximumLength(MaxSearchLength);

        RuleFor(x => x.Sort)
            .Must(sort => string.IsNullOrEmpty(sort) || ProductSort.All.Contains(sort))
            .WithMessage($"'{{PropertyName}}' must be one of: {string.Join(", ", ProductSort.All)}.");

        // An unknown category lists nothing rather than a 400: the tree is public, and an empty page says as much.
        RuleFor(x => x.Category).NotEqual(Guid.Empty);

        LocalisationRules.AskedLocale(this, x => x.Locale);

        // An unreadable cursor is the first page (§6.5); a readable one minted under another query is a client
        // holding a position in an ordering it is no longer asking for, so it is refused rather than misread.
        RuleFor(x => x.Cursor)
            .Must((query, cursor) =>
                ProductCursor.Decode(cursor)?.Matches(query.Ordering, query.Search, query.Category) ?? true)
            .WithMessage("'{PropertyName}' was issued for another sort, search or category; start again without it.");
    }
}

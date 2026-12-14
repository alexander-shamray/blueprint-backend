using Catalog.Domain.Products;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using FluentValidation;

namespace Catalog.Application.Products.PublishProduct;

/// <summary>The user-input half of the boundary, a field-keyed 400 before any handler runs (§6.3, §10.5).</summary>
public sealed class PublishProductValidator : AbstractValidator<PublishProductCommand>
{
    /// <summary>The <c>Name</c> column's width, which the listing's search shares (ADR-073).</summary>
    public const int MaxNameLength = 200;

    public PublishProductValidator()
    {
        // Guid.Empty would be one key for all of a caller's requests (§8.5); validation runs before a claim (§6.3).
        RuleFor(x => x.CommandId).NotEmpty();
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(MaxNameLength)
            .Must(BeVisibleText)
            .WithMessage("'{PropertyName}' must not contain control, format, line-break or broken characters.");

        // A key and never a URL (§10.8): the handler rebuilds the stored URL from the configured base, so no
        // scheme or host a seller sends reaches the page. Only the bound is checked here, since the seller's own
        // prefix is the principal's and the handler's to compare.
        RuleFor(x => x.ImageKey)
            .NotEmpty()
            .MaximumLength(ProductImageKeys.LongestDestinationKeyLength)
            .When(x => x.ImageKey is not null);

        PriceRules.Price(this, x => x.Amount, x => x.Currency);

        // The rules Product.Publish guards, so a bad unit or step is a 400 and not its guard's 500 (ADR-268). The
        // step's ceiling is OrderLimits.MaxQuantity: past it nobody could order the product (ADR-311).
        RuleFor(x => x.Unit)
            .Must(unit => UnitsOfMeasure.DecimalPlacesOf(unit!) is not null)
            .WithMessage("'{PropertyName}' must be a unit the platform lists.")
            .When(x => x.Unit is not null);
        RuleFor(x => x.QuantityStep)
            .GreaterThan(0m)
            .LessThanOrEqualTo(OrderLimits.MaxQuantity)
            .Must((command, step) => IsWithinUnit(step!.Value, command.Unit))
            .WithMessage("'{PropertyName}' must have no more decimal places than its unit allows.")
            .When(x => x.QuantityStep is not null);

        // Product.Publish's rule, since an order holds each line's upper bound (ADR-316).
        RuleFor(x => x.QuantityTolerance)
            .InclusiveBetween(0m, 1m)
            .Must(tolerance => decimal.Round(tolerance!.Value, Product.ToleranceDecimalPlaces) == tolerance)
            .WithMessage($"'{{PropertyName}}' must have no more than {Product.ToleranceDecimalPlaces} decimal places.")
            .When(x => x.QuantityTolerance is not null);

        TaxCategoryRules.TaxCategory(this, x => x.TaxCategory);

        IdentifierRules.Barcodes(this, x => x.Barcodes);
        IdentifierRules.AccountingName(this, x => x.AccountingName);
        IdentifierRules.ShelfLifeMargin(this, x => x.MinimumRemainingShelfLifeDays);

        LocalisationRules.Description(this, x => x.Description);
        LocalisationRules.Localisations(this, x => x.Localisations);
    }

    // An unlisted unit passes here, since the unit's own rule names it, and an omitted one is a piece.
    private static bool IsWithinUnit(decimal step, string? unit) =>
        UnitsOfMeasure.DecimalPlacesOf(unit ?? UnitsOfMeasure.Piece) is not { } places
        || decimal.Round(step, places) == step;

    // Every buyer reads the name, so one that reads differently from what it holds is a spoof (ADR-085): the
    // categories ThirdPartyText refuses (ADR-084). Its bound is MaximumLength's, and null and blank are NotEmpty's.
    internal static bool BeVisibleText(string? name) =>
        string.IsNullOrWhiteSpace(name) || ThirdPartyText.Recordable(name, int.MaxValue);
}

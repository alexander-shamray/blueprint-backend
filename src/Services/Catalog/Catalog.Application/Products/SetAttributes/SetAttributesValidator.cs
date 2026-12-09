using Catalog.Application.Products.PublishProduct;
using Catalog.Domain.Products;
using FluentValidation;

namespace Catalog.Application.Products.SetAttributes;

/// <summary>The user-input half of the boundary, a field-keyed 400 before any handler runs (§6.3, §10.5).</summary>
public sealed class SetAttributesValidator : AbstractValidator<SetAttributesCommand>
{
    public SetAttributesValidator()
    {
        // Guid.Empty would be one key for all of a caller's requests (§8.5); validation runs before a claim (§6.3).
        RuleFor(x => x.CommandId).NotEmpty();
        RuleFor(x => x.ProductId).NotEmpty();

        // A brand is a name a buyer reads, so it is held to a name's rules (ADR-085).
        RuleFor(x => x.Brand)
            .NotEmpty()
            .MaximumLength(Product.MaxBrandLength)
            .Must(PublishProductValidator.BeVisibleText)
            .WithMessage("'{PropertyName}' must not contain control, format, line-break or broken characters.")
            .When(x => x.Brand is not null);

        RuleFor(x => x.Composition)
            .NotEmpty()
            .MaximumLength(Product.MaxCompositionLength)
            .Must(LocalisationRules.BeText)
            .WithMessage(LocalisationRules.NotText)
            .When(x => x.Composition is not null);

        RuleFor(x => x.NetContentAmount)
            .NotNull()
            .When(x => x.NetContentUnit is not null)
            .GreaterThan(0m)
            .LessThanOrEqualTo(NetContent.MaxAmount)
            .Must(amount => amount is not { } a || decimal.Round(a, NetContent.DecimalPlaces) == a)
            .WithMessage($"'{{PropertyName}}' must have at most {NetContent.DecimalPlaces} decimal places.");
        RuleFor(x => x.NetContentUnit)
            .NotNull()
            .When(x => x.NetContentAmount is not null)
            .Must(unit => unit is null || NetContent.BaseUnitOf(unit) is not null)
            .WithMessage(
                $"'{{PropertyName}}' must be one of {NetContent.Gram}, {NetContent.Kilogram}, " +
                $"{NetContent.Millilitre} or {NetContent.Litre}.");

        RuleFor(x => x.ShelfLifeDays).InclusiveBetween(1, Product.MaxShelfLifeDays);
    }
}

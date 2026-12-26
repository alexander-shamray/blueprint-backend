using System.Linq.Expressions;
using Catalog.Application.Products.PublishProduct;
using Catalog.Domain.Products;
using Common.Application;
using FluentValidation;

namespace Catalog.Application.Products;

/// <summary>What ADR-283's members may hold, shared by every command that sets one (§6.3, §10.5).</summary>
internal static class IdentifierRules
{
    private const string NotVisible = "'{PropertyName}' must be visible characters with no space at either end.";

    public static void ExternalId<T>(AbstractValidator<T> validator, Expression<Func<T, string?>> externalId) =>
        Text(validator, externalId, Product.MaxExternalIdLength);

    /// <summary>The name column's width, so an accounting name fits where a product's name does (ADR-283).</summary>
    public static void AccountingName<T>(AbstractValidator<T> validator, Expression<Func<T, string?>> name) =>
        Text(validator, name, PublishProductValidator.MaxNameLength);

    public static void Barcodes<T>(
        AbstractValidator<T> validator,
        Expression<Func<T, IReadOnlyList<string>?>> barcodes) =>
        validator
            .RuleFor(barcodes)
            .Cascade(CascadeMode.Stop)
            .Must(values => values is null || HasRoomFor(values))
            .WithMessage($"'{{PropertyName}}' must hold at most {Product.MaxBarcodes} barcodes.")
            .Must(values => values is null || values.All(IsBarcode))
            .WithMessage(
                $"'{{PropertyName}}' must each be 1 to {ProductBarcode.MaxLength} visible characters with no space " +
                "at either end.");

    public static void ShelfLifeMargin<T>(AbstractValidator<T> validator, Expression<Func<T, int?>> days) =>
        validator.RuleFor(days).InclusiveBetween(0, Product.MaxShelfLifeMarginDays);

    /// <summary>The three below judge an import's record, which is refused alone and not as a 400 (ADR-362).</summary>
    public static bool IsExternalId(string? value) => IsVisible(value, Product.MaxExternalIdLength);

    public static bool IsAccountingName(string? value) => IsVisible(value, PublishProductValidator.MaxNameLength);

    public static bool AreBarcodes(IReadOnlyList<string> values) => HasRoomFor(values) && values.All(IsBarcode);

    private static bool HasRoomFor(IReadOnlyList<string> values) => values.Count <= Product.MaxBarcodes;

    private static bool IsBarcode(string? value) => IsVisible(value, ProductBarcode.MaxLength);

    private static void Text<T>(AbstractValidator<T> validator, Expression<Func<T, string?>> text, int maxLength) =>
        validator
            .RuleFor(text)
            .MaximumLength(maxLength)
            .Must(value => value is null || IsVisible(value, int.MaxValue))
            .WithMessage(NotVisible);

    // No space at an end: SQL Server's comparison ignores a trailing one and C#'s does not, and the unique indexes
    // and the aggregate must agree on which two are equal.
    private static bool IsVisible(string? value, int maxLength) =>
        ThirdPartyText.Recordable(value, maxLength) && value.Trim().Length == value.Length;
}

using Common.Application;

namespace Catalog.Application.Products.PublishProduct;

/// <summary>Imperative, named for the business intent, immutable (§6.4), and bound directly from the body.</summary>
/// <remarks>
/// <c>ImageKey</c> is the key a BFF upload returned and never a URL (§10.8); null publishes a product with no
/// image. A null <c>Unit</c>, step or tolerance is <c>Product.Publish</c>'s default (ADR-268).
/// </remarks>
public sealed record PublishProductCommand(
    Guid CommandId,
    string Name,
    string? ImageKey,
    // Nullable, so an omitted amount is the validator's 400 rather than a bound 0 and a free product.
    decimal? Amount,
    string Currency,
    string? Unit = null,
    decimal? QuantityStep = null,
    decimal? QuantityTolerance = null,
    // No external identifier: a product created in one step is not bound (ADR-283).
    IReadOnlyList<string>? Barcodes = null,
    string? AccountingName = null,
    int? MinimumRemainingShelfLifeDays = null,
    string? Description = null,
    IReadOnlyList<LocalisationInput>? Localisations = null,
    // Null is the default category of the deployment's tax table, which a later write may name once (ADR-340).
    string? TaxCategory = null) : ICommand<Result<Guid>>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.product.publish";
}

/// <summary>A product's name and description in one locale, a BCP 47 tag (ADR-284).</summary>
public sealed record LocalisationInput(string Locale, string Name, string? Description = null);

using Common.Application;

namespace Catalog.Application.Categories.LocaliseCategory;

/// <summary>Set a category's names per locale, whole (ADR-377).</summary>
/// <remarks>Keyed, not convergent: a stale repeat would put older names back (ADR-058).</remarks>
public sealed record LocaliseCategoryCommand(
    Guid CommandId,
    Guid CategoryId,
    // Nullable, so an omitted list is a 400 rather than every localisation removed.
    IReadOnlyList<CategoryLocalisationInput>? Localisations) : ICommand<Result>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.category.localise";
}

/// <summary>A category's name in one locale, a tag as a product's localisation has it (ADR-284).</summary>
public sealed record CategoryLocalisationInput(string Locale, string Name);

using Catalog.Domain.Products;
using Common.Domain;

namespace Catalog.Domain.Categories;

/// <summary>A <see cref="Category"/>'s name in one locale (ADR-377).</summary>
public sealed class CategoryLocalisation
{
    public string Locale { get; private set; }

    public string Name { get; private set; }

    // EF Core materialisation only, as Category's.
    private CategoryLocalisation()
    {
        Locale = null!;
        Name = null!;
    }

    public CategoryLocalisation(string locale, string name)
    {
        // Bug guards: the validator refuses each first (§5.7).
        if (string.IsNullOrWhiteSpace(locale) || locale.Length > ProductLocalisation.MaxLocaleLength)
            throw new DomainException("A localisation's locale is empty or too long.");
        if (string.IsNullOrWhiteSpace(name) || name.Length > Category.MaxNameLength)
            throw new DomainException("A localisation's name is empty or too long.");

        Locale = locale;
        Name = name;
    }

    /// <summary>Takes the name in place, keeping the row its locale keys.</summary>
    internal void Rename(string name) => Name = name;
}

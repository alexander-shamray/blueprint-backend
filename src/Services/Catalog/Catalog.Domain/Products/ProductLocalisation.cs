using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>A <see cref="Product"/>'s name and description in one locale (ADR-284).</summary>
public sealed class ProductLocalisation
{
    /// <summary>The longest tag RFC 5646 asks an implementation to hold.</summary>
    public const int MaxLocaleLength = 35;

    public string Locale { get; private set; }

    public string Name { get; private set; }

    public string? Description { get; private set; }

    // EF Core materialisation only, as Product's.
    private ProductLocalisation()
    {
        Locale = null!;
        Name = null!;
    }

    public ProductLocalisation(string locale, string name, string? description)
    {
        // Bug guards: the validator refuses each first (§5.7).
        if (string.IsNullOrWhiteSpace(locale) || locale.Length > MaxLocaleLength)
            throw new DomainException("A localisation's locale is empty or too long.");
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("A localisation must have a name.");
        if (description is { Length: > Product.MaxDescriptionLength })
            throw new DomainException("A localisation's description is too long.");

        Locale = locale;
        Name = name;
        Description = description;
    }

    /// <summary>Takes <paramref name="given"/>'s text in place, keeping the row its locale keys (ADR-304).</summary>
    /// <returns>True if the text changed.</returns>
    internal bool Rewrite(ProductLocalisation given)
    {
        bool changed = given.Name != Name || given.Description != Description;
        Name = given.Name;
        Description = given.Description;
        return changed;
    }
}

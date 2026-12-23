using Catalog.Domain.Products;
using Common.Domain;

namespace Catalog.Domain.Categories;

/// <summary>A node of the catalogue's category tree, which the operator keeps and products sit in (ADR-298).</summary>
/// <remarks>
/// Created under a parent that exists and never moved, so the tree has no cycle and a node's depth is fixed. It
/// raises nothing: no other context reads the tree, and no cached read holds it (ADR-298).
/// </remarks>
public sealed class Category : AggregateRoot<CategoryId>
{
    public const int MaxNameLength = 100;

    /// <summary>A root and four levels under it: deep enough for a shop's aisles, shallow enough to browse.</summary>
    public const int MaxLevels = 5;

    /// <summary>The whole tree is read in one response, so its size is bounded rather than paged (ADR-298).</summary>
    public const int MaxCategories = 1000;

    /// <summary>A product's bound, since a shop names its aisles in the languages it names its goods in.</summary>
    public const int MaxLocalisations = Product.MaxLocalisations;

    private readonly List<CategoryLocalisation> _localisations = [];

    /// <summary>The name a caller whose locale has no localisation reads.</summary>
    public string Name { get; private set; }

    /// <summary>The category's name per locale, one each (ADR-377).</summary>
    public IReadOnlyCollection<CategoryLocalisation> Localisations => _localisations;

    /// <summary>Null for a root.</summary>
    public CategoryId? Parent { get; private set; }

    /// <summary>Zero for a root, one more than its parent's otherwise.</summary>
    public int Depth { get; private set; }

    // EF Core materialisation only, as Product's.
    private Category()
    {
        Name = null!;
    }

    private Category(CategoryId id, string name, CategoryId? parent, int depth)
    {
        Id = id;
        Name = name;
        Parent = parent;
        Depth = depth;
    }

    /// <summary>A root where <paramref name="parent"/> is null, and a child of it otherwise.</summary>
    public static Category Create(string name, Category? parent)
    {
        // Bug guards: the validator and the handler refuse each first (§5.7).
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength)
            throw new DomainException("A category's name is empty or too long.");
        int depth = parent is null ? 0 : parent.Depth + 1;
        if (depth >= MaxLevels)
            throw new DomainException("A category cannot be nested that deep.");

        return new Category(CategoryId.New(), name, parent?.Id, depth);
    }

    /// <summary>Replaces the names per locale, whole; a locale that stays keeps its row (ADR-377).</summary>
    public void Localise(IReadOnlyCollection<CategoryLocalisation> localisations)
    {
        // Bug guards: the validator refuses each first (§5.7).
        if (localisations.Count > MaxLocalisations)
            throw new DomainException("A category has too many localisations.");
        if (localisations.DistinctBy(l => l.Locale, StringComparer.OrdinalIgnoreCase).Count() != localisations.Count)
            throw new DomainException("A category has two localisations for one locale.");

        _localisations.RemoveAll(held => !localisations.Any(given => IsLocaleOf(given, held)));
        foreach (CategoryLocalisation given in localisations)
        {
            if (_localisations.Find(held => IsLocaleOf(given, held)) is { } held)
                held.Rename(given.Name);
            else
                _localisations.Add(given);
        }
    }

    // One locale has one row, whatever case a tag arrives in, as the guard above counts them.
    private static bool IsLocaleOf(CategoryLocalisation given, CategoryLocalisation held) =>
        string.Equals(given.Locale, held.Locale, StringComparison.OrdinalIgnoreCase);
}

using Common.Domain;

namespace Catalog.Domain.Categories;

/// <summary>A node of the catalogue's category tree, which the operator keeps and products sit in (ADR-297).</summary>
/// <remarks>
/// Created under a parent that exists and never moved, so the tree has no cycle and a node's depth is fixed. It
/// raises nothing: no other context reads the tree, and no cached read holds it (ADR-297).
/// </remarks>
public sealed class Category : AggregateRoot<CategoryId>
{
    public const int MaxNameLength = 100;

    /// <summary>A root and four levels under it: deep enough for a shop's aisles, shallow enough to browse.</summary>
    public const int MaxLevels = 5;

    /// <summary>The whole tree is read in one response, so its size is bounded rather than paged (ADR-297).</summary>
    public const int MaxCategories = 1000;

    public string Name { get; private set; }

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
}

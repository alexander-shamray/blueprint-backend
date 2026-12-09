namespace Catalog.Domain.Categories;

/// <summary>Collection-like access to the aggregate root, one per aggregate (§5.6).</summary>
/// <remarks>Writes load through here; the tree's read goes through Dapper, never here (§6.5).</remarks>
public interface ICategoryRepository
{
    Task<Category?> GetAsync(CategoryId id, CancellationToken ct);

    void Add(Category category);

    /// <summary>How many categories the tree holds, held against a second writer until the transaction ends.</summary>
    Task<int> CountAsync(CancellationToken ct);

    /// <summary>Whether a sibling under <paramref name="parent"/>, or a root where it is null, has the name.</summary>
    /// <remarks>In the column's collation, so it agrees with the unique index it stands before (ADR-297).</remarks>
    Task<bool> IsNameTakenAsync(CategoryId? parent, string name, CancellationToken ct);
}

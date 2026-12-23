using Catalog.Domain.Categories;
using Microsoft.EntityFrameworkCore;

namespace Catalog.Infrastructure.Persistence;

/// <summary>§5.6's implementation half, matching the port.</summary>
internal sealed class CategoryRepository(CatalogDbContext db) : ICategoryRepository
{
    public Task<Category?> GetAsync(CategoryId id, CancellationToken ct) =>
        db.Set<Category>()
            .Include(c => c.Localisations)
            .SingleOrDefaultAsync(c => c.Id == id, ct);

    public void Add(Category category) => db.Add(category);

    public Task LockAsync(CategoryId id, CancellationToken ct) =>
        db.Database
            .SqlQuery<Guid>(
                $"SELECT Value = c.Id FROM catalog.Categories c WITH (UPDLOCK, HOLDLOCK) WHERE c.Id = {id.Value}")
            .ToListAsync(ct);

    // UPDLOCK and HOLDLOCK keep the table's range until the commit, so a second writer waits here and counts the
    // first's row, and the name read after it sees that row too (ProductRepository's form, ADR-283).
    public async Task<int> CountAsync(CancellationToken ct) =>
        await db.Database
            .SqlQuery<int>(
                $"""
                SELECT Value = COUNT(*)
                FROM catalog.Categories c WITH (UPDLOCK, HOLDLOCK)
                """)
            .SingleAsync(ct);

    public async Task<bool> IsNameTakenAsync(CategoryId? parent, string name, CancellationToken ct)
    {
        Guid? parentId = parent?.Value;
        List<Guid> holders = await db.Database
            .SqlQuery<Guid>(
                $"""
                SELECT Value = c.Id
                FROM catalog.Categories c WITH (UPDLOCK, HOLDLOCK)
                WHERE (c.ParentId = {parentId} OR (c.ParentId IS NULL AND {parentId} IS NULL))
                    AND c.Name = {name}
                """)
            .ToListAsync(ct);

        return holders.Count > 0;
    }
}

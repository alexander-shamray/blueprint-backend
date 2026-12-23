using Catalog.Domain.Categories;
using Common.Application;

namespace Catalog.Application.Categories.LocaliseCategory;

/// <summary>Loads the category, and the aggregate takes the names (ADR-377).</summary>
/// <remarks>The permission is the endpoint's: the tree is the operator's, and no caller owns a node (§11.4).</remarks>
public sealed class LocaliseCategoryHandler(ICategoryRepository categories)
    : ICommandHandler<LocaliseCategoryCommand, Result>
{
    public async Task<Result> HandleAsync(LocaliseCategoryCommand command, CancellationToken ct)
    {
        var id = new CategoryId(command.CategoryId);

        // Before the load: the write touches only the localisations' rows, which the row version never checks.
        await categories.LockAsync(id, ct);
        if (await categories.GetAsync(id, ct) is not { } category)
            return Result.Failure(CategoryErrors.NotFound);

        // Non-null by the validator, which runs before any handler (§6.3).
        category.Localise([.. command.Localisations!.Select(l => new CategoryLocalisation(l.Locale, l.Name))]);

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}

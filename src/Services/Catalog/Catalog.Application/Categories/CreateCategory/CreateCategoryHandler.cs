using Catalog.Domain.Categories;
using Common.Application;

namespace Catalog.Application.Categories.CreateCategory;

/// <summary>Checks the tree's bounds and the sibling's name, and adds the node (ADR-297).</summary>
/// <remarks>The permission is the endpoint's: the tree is the operator's, and no caller owns a node (§11.4).</remarks>
public sealed class CreateCategoryHandler(ICategoryRepository categories)
    : ICommandHandler<CreateCategoryCommand, Result<Guid>>
{
    public async Task<Result<Guid>> HandleAsync(CreateCategoryCommand command, CancellationToken ct)
    {
        Category? parent = null;
        if (command.ParentId is { } parentId)
        {
            parent = await categories.GetAsync(new CategoryId(parentId), ct);
            if (parent is null)
                return Result.Failure<Guid>(CategoryErrors.ParentNotFound);
            if (parent.Depth + 1 >= Category.MaxLevels)
                return Result.Failure<Guid>(CategoryErrors.TooDeep);
        }

        // Each read holds its range to the commit, so a second writer waits and is refused by the rule (ADR-283).
        if (await categories.CountAsync(ct) >= Category.MaxCategories)
            return Result.Failure<Guid>(CategoryErrors.TreeFull);
        if (await categories.IsNameTakenAsync(parent?.Id, command.Name, ct))
            return Result.Failure<Guid>(CategoryErrors.NameTaken);

        var category = Category.Create(command.Name, parent);
        categories.Add(category);

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success(category.Id.Value);
    }
}

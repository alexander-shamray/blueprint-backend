using Common.Application;

namespace Catalog.Application.Categories.CreateCategory;

/// <summary>Add a category to the tree, as a root where <c>ParentId</c> is null (ADR-298).</summary>
public sealed record CreateCategoryCommand(Guid CommandId, string Name, Guid? ParentId = null)
    : ICommand<Result<Guid>>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.category.create";
}

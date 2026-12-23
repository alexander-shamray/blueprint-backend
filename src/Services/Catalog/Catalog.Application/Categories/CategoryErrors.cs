using Catalog.Domain.Categories;
using Common.Application;

namespace Catalog.Application.Categories;

/// <summary>Every <see cref="Error"/> Catalog's category slice returns, constructed here alone (§10.5).</summary>
public static class CategoryErrors
{
    public static readonly Error NotFound = Error.NotFound("category.not_found", "No category with that id.");

    /// <summary>A rule failure and not a 404: the id is a body member, and the route named no category.</summary>
    public static readonly Error ParentNotFound =
        Error.Rule("category.parent_not_found", "No category with the parent's id.");

    public static readonly Error NameTaken =
        Error.Rule("category.name_taken", "Another category under the same parent has that name.");

    public static readonly Error TooDeep =
        Error.Rule("category.too_deep", $"A category tree is at most {Category.MaxLevels} levels deep.");

    /// <summary>The tree is read whole, so its size is a bound rather than a page (ADR-298).</summary>
    public static readonly Error TreeFull =
        Error.Rule("category.tree_full", $"The category tree already holds {Category.MaxCategories} categories.");
}

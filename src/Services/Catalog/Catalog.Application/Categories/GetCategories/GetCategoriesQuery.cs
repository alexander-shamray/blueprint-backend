using Common.Application;

namespace Catalog.Application.Categories.GetCategories;

/// <summary>The whole category tree, bounded by <c>Category.MaxCategories</c> rather than paged (ADR-297).</summary>
public sealed record GetCategoriesQuery : IQuery<IReadOnlyList<CategoryDto>>;

/// <summary>One node, which a client builds the tree from by <see cref="ParentId"/>, null for a root.</summary>
public sealed record CategoryDto(Guid CategoryId, string Name, Guid? ParentId);

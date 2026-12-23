using Common.Application;

namespace Catalog.Application.Categories.GetCategories;

/// <summary>
/// The whole category tree, bounded by <c>Category.MaxCategories</c> rather than paged (ADR-298), each node named in
/// <c>locale</c> where it has a name for it (ADR-376).
/// </summary>
public sealed record GetCategoriesQuery(string? Locale = null) : IQuery<IReadOnlyList<CategoryDto>>;

/// <summary>One node, which a client builds the tree from by <see cref="ParentId"/>, null for a root.</summary>
public sealed record CategoryDto(Guid CategoryId, string Name, Guid? ParentId);

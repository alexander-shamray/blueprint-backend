namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// A listed product the search matched, with its listing keys: the name and instant a searched page is ordered by
/// and the category it is narrowed by, so the page is cut in memory and its statement reads only its rows (ADR-309).
/// </summary>
public sealed record ProductMatch(Guid Id, string Name, DateTimeOffset PublishedAt, Guid? CategoryId);

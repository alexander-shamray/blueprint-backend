namespace Catalog.Application.Products.GetProductSuggestions;

/// <summary>The suggested names, the closest first, each once whatever its case (ADR-312).</summary>
public sealed record ProductSuggestionsDto(IReadOnlyList<string> Names);

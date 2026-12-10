using Common.Application;

namespace Catalog.Application.Products.GetProductSuggestions;

/// <summary>
/// The names a shopper's text so far may be completing, matched as the listing's <c>q</c> is matched (ADR-312), at
/// most <c>Limit</c> of them, or the handler's ceiling where it is null.
/// </summary>
public sealed record GetProductSuggestionsQuery(string? Q, int? Limit) : IQuery<ProductSuggestionsDto>
{
    /// <summary>The text to complete, trimmed, and null where a blank <c>q</c> asks for none.</summary>
    public string? Prefix => string.IsNullOrWhiteSpace(Q) ? null : Q.Trim();
}

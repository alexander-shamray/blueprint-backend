using Common.Application;

namespace Catalog.Application.Products.SearchPrices;

/// <summary>The products a shopper's words find, priced in one currency, for §9.7's hop (ADR-351).</summary>
public sealed record SearchPricesQuery(string Search, string Currency, int Limit) : IQuery<FoundPrices>;

// Removed with: Catalog
extern alias WebBff;

using WebBff::Catalog.Pricing.V1;
using WebBff::Web.Bff;
using PricingClient = WebBff::Catalog.Pricing.V1.Pricing.PricingClient;

namespace Platform.Composite.Tests;

/// <summary>The cases on Catalog's prices (ADR-227).</summary>
public sealed partial class InProcessParityTests
{
    public const string GetPrices = "/catalog.pricing.v1.Pricing/GetPrices";
    public const string SearchPrices = "/catalog.pricing.v1.Pricing/SearchPrices";

    static partial void AddCatalog(List<ParityCase> cases)
    {
        cases.Add(new(
            GetPrices,
            "a product on sale is priced",
            "Walnut desk lamp",
            (world, seed, _) => PricesAsync(world, seed.Currency, seed.Product)));
        cases.Add(new(
            GetPrices,
            "an id that is no GUID is the caller's error",
            "InvalidArgument: product_id[0] is not a GUID.",
            (world, seed, _) => PricesAsync(world, seed.Currency, NotAGuid)));
        cases.Add(new(
            GetPrices,
            "a currency the owner's validator refuses",
            "InvalidArgument: Currency",
            (world, seed, _) => PricesAsync(world, "EURO", seed.Product)));
        cases.Add(new(
            SearchPrices,
            "a word of a name finds the product, priced",
            "Walnut desk lamp",
            (world, seed, _) => SearchAsync(world, seed.Currency, "walnut")));
        cases.Add(new(
            SearchPrices,
            "a word no product carries finds nothing",
            "SearchPricesReply { }",
            (world, seed, _) => SearchAsync(world, seed.Currency, "zzyzx")));
        cases.Add(new(
            SearchPrices,
            "a search the owner's validator refuses",
            "InvalidArgument: Search",
            (world, seed, _) => SearchAsync(world, seed.Currency, "")));
    }

    private static async Task<string> PricesAsync(CompositeWorld world, string currency, params object[] products)
    {
        GetPricesRequest request = new() { Currency = currency };
        request.ProductId.AddRange(products.Select(product => product.ToString()));

        return Shown(await BffClient<PricingClient>(world, PricingHop.ClientName).GetPricesAsync(request));
    }

    private static async Task<string> SearchAsync(CompositeWorld world, string currency, string query)
    {
        SearchPricesRequest request = new() { Query = query, Currency = currency, Limit = 10 };

        return Shown(await BffClient<PricingClient>(world, PricingHop.ClientName).SearchPricesAsync(request));
    }
}

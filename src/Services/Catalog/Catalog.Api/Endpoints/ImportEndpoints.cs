using Catalog.Application.Products.GetBoundProduct;
using Catalog.Application.Products.ImportPrices;
using Catalog.Application.Products.ImportProducts;
using Catalog.Application.Products.Imports;
using Common.Application;
using Common.Web;

namespace Catalog.Api.Endpoints;

/// <summary>What the service that reads another system's catalogue calls, directly and for a seller it names
/// (ADR-362).</summary>
public static class ImportEndpoints
{
    private static readonly string[] SampleBarcodes = ["4006381333931"];

    // Arrays, since a collection expression of a read-only list compiles a type into the global namespace (§4.2).
    private static readonly ProductRecord[] SampleProducts =
        [new("000-1742", "LAMP DESK WALNUT 40W", "C62", SampleBarcodes, true, false)];

    private static readonly PriceRecord[] SamplePrices = [new("000-1742", 54.90m, "EUR")];

    private static readonly Guid SampleSeller = Guid.Parse("0199b0c4-1a2b-7c3d-8e4f-5a6b7c8d9e0f");

    public static void MapImportEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/catalog/imports")
            .WithTags("Imports")
            .RequireAuthorization(CatalogPermissions.Import);

        // Bound straight from the body, since the wire shape and the command are identical primitives.
        group
            .MapPost(
                "/products",
                async (ImportProductsCommand command, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<ImportResult> result = await dispatcher.SendAsync(command, ct);

                    return result.ToHttpResult();
                })
            // Each record sets its members whole, so a repeat finds them set (ADR-058, ADR-362).
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new ImportProductsCommand(SampleSeller, SampleProducts))
            .Produces<ImportResult>()
            .WithName("ImportProducts");

        group
            .MapPost(
                "/prices",
                async (ImportPricesCommand command, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<ImportResult> result = await dispatcher.SendAsync(command, ct);

                    return result.ToHttpResult();
                })
            // An absolute price, on the same terms.
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new ImportPricesCommand(SampleSeller, SamplePrices))
            .Produces<ImportResult>()
            .WithName("ImportPrices");

        // In the query and not the path, since an external identifier may hold a slash.
        group
            .MapGet(
                "/products",
                async (Guid sellerId, string externalId, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<BoundProductDto> result =
                        await dispatcher.QueryAsync(new GetBoundProductQuery(sellerId, externalId), ct);

                    return result.ToHttpResult();
                })
            .Produces<BoundProductDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetBoundProduct");
    }
}

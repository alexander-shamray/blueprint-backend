using Common.Application;
using Common.Web;
using Inventory.Application.Locations.GetLocations;
using Inventory.Application.Stock.ImportStock;

namespace Inventory.Api.Endpoints;

/// <summary>
/// What the service that reads another system's figures calls (ADR-332), directly: its permission is not the one the
/// gateway's inventory-admin route asks for.
/// </summary>
public static class ImportEndpoints
{
    public static void MapImportEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/inventory/imports")
            .WithTags("Imports")
            .RequireAuthorization(InventoryPermissions.Import);

        // Bound straight from the body, since the wire shape and the command are identical primitives.
        group
            .MapPost(
                "/stock",
                async (ImportStockCommand command, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<ImportStockResult> result = await dispatcher.SendAsync(command, ct);

                    return result.ToHttpResult();
                })
            // Absolute figures, and a settlement that marks its lines, so a repeat moves nothing (ADR-058, ADR-332).
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(
                new ImportStockCommand(
                    Guid.Parse("0199b0c4-0c1e-7f7d-9c46-e46f8091a213"),
                    nameof(ImportKind.Changes),
                    Guid.Parse("0199b0c4-7a10-7b42-9d6e-3f5a7b8c9d0e"),
                    Last: true,
                    [
                        new StockRecord(
                            Guid.Parse("5eed0000-0000-0000-0000-000000000001"),
                            "L-2207",
                            12.5m,
                            new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero),
                            new DateTimeOffset(2027, 2, 22, 0, 0, 0, TimeSpan.Zero))
                    ],
                    [Guid.Parse("0199b0c4-1d2e-7a3b-8c4d-5e6f7a8b9c0d")],
                    new DateTimeOffset(2027, 1, 15, 9, 30, 0, TimeSpan.Zero)))
            .Produces<ImportStockResult>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ImportStock");

        // The operator's read again, on the permission the importer holds: it has to know which locations another
        // system counts (ADR-368).
        group
            .MapGet(
                "/locations",
                async (IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(await dispatcher.QueryAsync(new GetLocationsQuery(), ct)))
            .Produces<IReadOnlyList<LocationDto>>()
            .WithName("GetImportLocations");
    }
}

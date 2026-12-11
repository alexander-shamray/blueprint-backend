using Common.Application;
using Common.Web;
using Inventory.Application.Locations.CreateLocation;
using Inventory.Application.Locations.GetLocations;
using Inventory.Application.Locations.RenameLocation;
using Inventory.Application.Locations.RerankLocation;
using Inventory.Application.Locations.SetLocationEnabled;
using Inventory.Application.Locations.SetStockSource;

namespace Inventory.Api.Endpoints;

/// <summary>
/// The places stock is kept (ADR-317), one static class per aggregate (ADR-015); the gateway's inventory-admin
/// route already matches every one.
/// </summary>
public static class LocationEndpoints
{
    public static void MapLocationEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/inventory/locations")
            .WithTags("Locations")
            .RequireAuthorization(InventoryPermissions.Admin);

        // Bound straight from the body, since the wire shape and the command are identical primitives.
        group
            .MapPost(
                "/",
                async (CreateLocationCommand command, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<Guid> result = await dispatcher.SendAsync(command, ct);

                    return result.ToHttpResult();
                })
            .WithRequestExample(
                new CreateLocationCommand(Guid.Parse("0199b0c4-0c1e-7f7d-9c46-e46f8091a213"), "WH-NORTH", "North", 1))
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("CreateLocation");

        group
            .MapPut(
                "/{id:guid}/name",
                async (Guid id, RenameLocationRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(new RenameLocationCommand(id, request.Name), ct);

                    return result.ToHttpResult();
                })
            // An absolute name, so a repeat sets what the first set (ADR-058).
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new RenameLocationRequest("North warehouse"))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RenameLocation");

        group
            .MapPut(
                "/{id:guid}/rank",
                async (Guid id, RerankLocationRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(new RerankLocationCommand(id, request.Rank), ct);

                    return result.ToHttpResult();
                })
            // An absolute rank, so a repeat sets what the first set (ADR-058).
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new RerankLocationRequest(2))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RerankLocation");

        group
            .MapPut(
                "/{id:guid}/enabled",
                async (Guid id, SetLocationEnabledRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(new SetLocationEnabledCommand(id, request.Enabled), ct);

                    return result.ToHttpResult();
                })
            // An absolute flag, so a repeat sets what the first set and announces nothing (ADR-058, ADR-321).
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new SetLocationEnabledRequest(true))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("SetLocationEnabled");

        group
            .MapPut(
                "/{id:guid}/stock-source",
                async (Guid id, SetStockSourceRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(new SetStockSourceCommand(id, request.StockSource), ct);

                    return result.ToHttpResult();
                })
            // An absolute source, so a repeat sets what the first set (ADR-058, ADR-321).
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new SetStockSourceRequest("External"))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("SetStockSource");

        // Every location in one response: Location.MaxLocations bounds it, so it is not paged (ADR-317).
        group
            .MapGet(
                "/",
                async (IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(await dispatcher.QueryAsync(new GetLocationsQuery(), ct)))
            .Produces<IReadOnlyList<LocationDto>>()
            .WithName("GetLocations");
    }
}

public sealed record RenameLocationRequest(string Name);

// int? for the reason RerankLocationCommand gives: `{}` must be a 400, not a move to the front.
public sealed record RerankLocationRequest(int? Rank);

// bool? for the reason SetLocationEnabledCommand gives: `{}` must be a 400, not a disable.
public sealed record SetLocationEnabledRequest(bool? Enabled);

public sealed record SetStockSourceRequest(string? StockSource);

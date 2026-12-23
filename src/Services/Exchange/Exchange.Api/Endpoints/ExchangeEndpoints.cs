using Common.Application;
using Common.Web;
using Exchange.Application.Flows.GetStatus;
using Exchange.Application.Flows.RequestFull;
using Exchange.Application.Journal.GetRefusals;

namespace Exchange.Api.Endpoints;

/// <summary>What a person sees of the exchange with an ERP, and may ask of it (ADR-368).</summary>
public static class ExchangeEndpoints
{
    private const int DefaultLimit = 50;

    public static void MapExchangeEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/exchange")
            .WithTags("Exchange")
            .RequireAuthorization(ExchangePermissions.Admin);

        group
            .MapGet(
                "/status",
                async (IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(await dispatcher.QueryAsync(new GetStatusQuery(), ct)))
            .Produces<ExchangeStatus>()
            .WithName("GetExchangeStatus");

        group
            .MapGet(
                "/refusals",
                async (string? flow, string? cursor, int? limit, IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(
                        await dispatcher.QueryAsync(new GetRefusalsQuery(flow, cursor, limit ?? DefaultLimit), ct)))
            .Produces<CursorPage<RefusalDto>>()
            .WithName("GetRefusals");

        // Bound straight from the body, since the wire shape and the command are identical primitives.
        RouteHandlerBuilder full = group.MapPost(
            "/full",
            async (RequestFullCommand command, IDispatcher dispatcher, CancellationToken ct) =>
            {
                Result result = await dispatcher.SendAsync(command, ct);

                return result.ToHttpResult();
            });

        // A repeat asks for what is asked for already, or reads again what every import takes as it stood.
        full
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new RequestFullCommand("stock"))
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("RequestFullExchange");
    }
}

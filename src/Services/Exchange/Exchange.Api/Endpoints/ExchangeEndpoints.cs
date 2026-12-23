using Common.Application;
using Common.Web;
using Exchange.Application.Flows.GetStatus;
using Exchange.Application.Flows.RequestFull;
using Exchange.Application.Journal.GetRefusals;
using Exchange.Application.Sales.CloseDocument;
using Exchange.Application.Sales.GetDocuments;
using Exchange.Application.Sales.ResendDocument;

namespace Exchange.Api.Endpoints;

/// <summary>What a person sees of the exchange with an ERP, and may ask of it (ADR-368, ADR-370).</summary>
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

        group
            .MapGet(
                "/documents",
                async (string? cursor, int? limit, IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(
                        await dispatcher.QueryAsync(new GetRefusedDocumentsQuery(cursor, limit ?? DefaultLimit), ct)))
            .Produces<CursorPage<RefusedDocumentDto>>()
            .WithName("GetRefusedDocuments");

        RouteHandlerBuilder resend = group.MapPost(
            "/documents/{id:guid}/resend",
            async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
            {
                Result<ResentDocument> result = await dispatcher.SendAsync(new ResendDocumentCommand(id), ct);

                return result.ToHttpResult();
            });

        // A repeat is answered with the document the first sent in its place.
        resend
            .RetrySafe(RetrySafety.Convergent)
            .Produces<ResentDocument>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ResendDocument");

        RouteHandlerBuilder close = group.MapPost(
            "/documents/{id:guid}/close",
            async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
            {
                Result result = await dispatcher.SendAsync(new CloseDocumentCommand(id), ct);

                return result.ToHttpResult();
            });

        // A repeat finds it closed, at the moment the first closed it.
        close
            .RetrySafe(RetrySafety.Convergent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("CloseDocument");
    }
}

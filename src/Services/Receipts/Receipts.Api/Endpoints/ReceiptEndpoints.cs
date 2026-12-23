using Common.Application;
using Receipts.Application.Orders.GetReceipts;

namespace Receipts.Api.Endpoints;

public static class ReceiptEndpoints
{
    public static void MapReceiptEndpoints(this IEndpointRouteBuilder app)
    {
        // No permission on the group, since a customer holds none: the query answers only the order's own customer,
        // and the admin permission widens it to any order (ADR-366).
        app
            .MapGroup("/v1/receipts")
            .WithTags("Receipts")
            .RequireAuthorization()
            .MapGet(
                "/{orderId:guid}",
                async (
                    Guid orderId,
                    HttpContext http,
                    ICurrentUser user,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                {
                    // Whoever holds a verification value can open the receipt, so no cache may keep one.
                    http.Response.Headers.CacheControl = "no-store";

                    OrderReceiptsView? receipts = await dispatcher.QueryAsync(
                        new GetReceiptsQuery(orderId, user.HasPermission(ReceiptsPermissions.Admin)),
                        ct);

                    return receipts is null ? Results.NotFound() : Results.Ok(receipts);
                })
            .Produces<OrderReceiptsView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetReceipts");
    }
}

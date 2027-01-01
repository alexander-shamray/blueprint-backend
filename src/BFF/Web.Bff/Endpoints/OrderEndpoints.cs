// Removed with: Ordering
using Common.Application;
using Common.Web;
using Microsoft.AspNetCore.Mvc;
using Web.Bff.Orders;

namespace Web.Bff.Endpoints;

/// <summary>E.6.10's buyer order read, served from ADR-051's projection and calling nothing.</summary>
public static class OrderEndpoints
{
    public static void MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/orders")
            .WithTags("Orders")
            // Fail closed at the group (§11.4); the subject below is the principal's, never the request's (§10.7).
            .RequireAuthorization();

        // CursorPage, not Result (§6.2): a list has no failure to map.
        group
            .MapGet(
                "/",
                async (
                    string? cursor,
                    string? locale,
                    ICurrentUser user,
                    OrderReader orders,
                    CancellationToken ct,
                    int limit = OrderPage.DefaultLimit) =>
                    Results.Ok(
                        user.TryGetId(out Guid buyer)
                            ? await orders.ListAsync(buyer, cursor, limit, locale, ct)
                            : new CursorPage<OrderSummary>([], null)))
            .WithName("ListOrders");

        group
            .MapGet(
                "/{id:guid}",
                async (Guid id, string? locale, ICurrentUser user, OrderReader orders, CancellationToken ct) =>
                    (user.TryGetId(out Guid buyer)
                        ? await orders.FindAsync(buyer, id, locale, ct)
                        : Result.Failure<OrderDetail>(OrderReadErrors.NotFound)).ToHttpResult())
            .WithName("GetOrder");

        // ADR-108: the detail route's answer first, then its changes. A 404 is answered before a stream opens.
        group
            .MapGet(
                "/{id:guid}/events",
                async (
                    Guid id,
                    string? locale,
                    [FromHeader(Name = "Last-Event-ID")] string? lastEventId,
                    HttpContext context,
                    ICurrentUser user,
                    OrderReader orders,
                    OrderEventStream stream,
                    CancellationToken ct) =>
                {
                    Result<OrderDetail> first = user.TryGetId(out Guid buyer)
                        ? await orders.FindAsync(buyer, id, locale, ct)
                        : Result.Failure<OrderDetail>(OrderReadErrors.NotFound);

                    if (first.IsFailure)
                        return first.ToHttpResult();

                    await stream.RunAsync(context, buyer, first.Value, locale, lastEventId, ct);

                    return Results.Empty;
                })
            .WithName("StreamOrderEvents")
            .RequireRateLimiting(OrderStreamPolicy.Name);   // ADR-222: held for the stream's life
    }
}

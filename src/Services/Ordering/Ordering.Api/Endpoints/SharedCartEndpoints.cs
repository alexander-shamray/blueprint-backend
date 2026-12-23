using Common.Application;
using Common.Web;
using Microsoft.AspNetCore.Mvc;
using Ordering.Application.Carts.GetCart;
using Ordering.Application.Carts.Sharing;
using Ordering.Application.Carts.Sharing.AdoptSharedCart;
using Ordering.Application.Carts.Sharing.GetReturnedCarts;
using Ordering.Application.Carts.Sharing.GetSharedCart;
using Ordering.Application.Carts.Sharing.ReturnSharedCart;
using Ordering.Application.Carts.Sharing.SettleDifference;
using Ordering.Application.Carts.Sharing.ShareCart;
using Ordering.Domain.Carts;

namespace Ordering.Api.Endpoints;

/// <summary>A cart shared by a link, copied by whoever holds it and returned edited (ADR-355).</summary>
/// <remarks>All but the link's own read change or show a customer's cart, so they are under <c>/v1/cart</c> and take
/// what it takes (ADR-349).</remarks>
public static class SharedCartEndpoints
{
    /// <summary>Where a link's token travels, and never in a path, which a log keeps.</summary>
    public const string HeaderName = "X-Shared-Cart";

    public static void MapSharedCartEndpoints(this IEndpointRouteBuilder app)
    {
        app
            .MapGet(
                "/v1/shared-cart",
                async (
                    [FromHeader(Name = HeaderName)] string? token,
                    IDispatcher dispatcher,
                    HttpContext http,
                    CancellationToken ct) =>
                {
                    // One address answers every link, and `own` turns on the caller.
                    http.Response.Headers.CacheControl = "no-store";

                    return (await dispatcher.QueryAsync(new GetSharedCartQuery(SharedCartToken.Read(token)), ct))
                        .ToHttpResult();
                })
            .WithTags("Cart")
            .AllowAnonymous()
            .Produces<SharedCartView>()
            .WithName("GetSharedCart");

        RouteGroupBuilder group = app
            .MapGroup("/v1/cart")
            .WithTags("Cart")
            .RequireAuthorization(OrderingPermissions.Write);

        group
            .MapPost(
                "/share",
                async (IDispatcher dispatcher, HttpContext http, CancellationToken ct) =>
                {
                    Result<CartShared> shared = await dispatcher.SendAsync(new ShareCartCommand(), ct);
                    if (shared.IsFailure)
                        return shared.ToHttpResult();

                    // This body holds the link's secret, which the edge must not compress (ADR-020).
                    http.Response.Headers.CacheControl = "no-store, no-transform";

                    return Results.Ok(new SharedCartLink(shared.Value.Key.Token, shared.Value.ExpiresAt));
                })
            // An unchanged cart keeps the link it has (ADR-355).
            .RetrySafe(RetrySafety.Convergent)
            .Produces<SharedCartLink>()
            .WithName("ShareCart");

        group
            .MapPost(
                "/copy",
                (
                    [FromHeader(Name = HeaderName)] string? token,
                    AdoptSharedCartRequest request,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                    CartEndpoints.AnswerAsync(
                        dispatcher,
                        new AdoptSharedCartCommand(SharedCartToken.Read(token), request.Replace),
                        ct))
            // A cart that is the link's copy already is left as it is (ADR-355).
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new AdoptSharedCartRequest(Replace: true))
            .Produces<CartView>()
            .WithName("AdoptSharedCart");

        group
            .MapPost(
                "/copy/return",
                async (
                    [FromHeader(Name = HeaderName)] string? token,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                {
                    Result<int> returned = await dispatcher.SendAsync(new ReturnSharedCartCommand(token), ct);

                    return returned.IsSuccess
                        ? Results.Ok(new ReturnedCopy(returned.Value))
                        : returned.ToHttpResult();
                })
            // A copy not edited since brings back nothing its sender has settled (ADR-355).
            .RetrySafe(RetrySafety.Convergent)
            .Produces<ReturnedCopy>()
            .WithName("ReturnSharedCart");

        group
            .MapGet(
                "/returned",
                async (IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(await dispatcher.QueryAsync(new GetReturnedCartsQuery(), ct)))
            .Produces<IReadOnlyList<ReturnedCartView>>()
            .WithName("GetReturnedCarts");

        group
            .MapPut(
                "/returned/{returnedCartId:guid}/differences/{productId:guid}",
                (
                    Guid returnedCartId,
                    Guid productId,
                    SettleDifferenceRequest request,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                    CartEndpoints.AnswerAsync(
                        dispatcher,
                        new SettleDifferenceCommand(returnedCartId, productId, request.Apply),
                        ct))
            // The first settles it, and a repeat finds it settled (ADR-355).
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new SettleDifferenceRequest(Apply: true))
            .Produces<CartView>()
            .WithName("SettleReturnedDifference");
    }
}

/// <param name="Token">What the client puts in the link, after its <c>#</c>, where no server is sent it.</param>
public sealed record SharedCartLink(string Token, DateTimeOffset ExpiresAt);

/// <param name="Replace">True to give up what the caller's cart holds; without it only an empty cart takes a copy.
/// </param>
public sealed record AdoptSharedCartRequest(bool Replace = false);

/// <param name="Differences">In how many products the copy differs from what was shared; zero shows the sender
/// nothing.</param>
public sealed record ReturnedCopy(int Differences);

/// <param name="Apply">True to take the difference into the cart, false to leave it out; required.</param>
public sealed record SettleDifferenceRequest(bool? Apply);

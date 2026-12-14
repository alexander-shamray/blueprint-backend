using Common.Application;
using Common.Web;
using Microsoft.AspNetCore.Mvc;
using Ordering.Application.Carts.GetCart;
using Ordering.Application.Carts.Visitors;
using Ordering.Application.Carts.Visitors.EmptyVisitorCart;
using Ordering.Application.Carts.Visitors.GetVisitorCart;
using Ordering.Application.Carts.Visitors.OpenVisitorCart;
using Ordering.Application.Carts.Visitors.RemoveVisitorCartLine;
using Ordering.Application.Carts.Visitors.SetVisitorCartLine;
using Ordering.Application.Carts.Visitors.SetVisitorCartTerms;
using Ordering.Domain.Carts;

namespace Ordering.Api.Endpoints;

/// <summary>The cart of a caller who has not signed in, at <c>/v1/visitor-cart</c> (ADR-350).</summary>
/// <remarks>Anonymous, because the caller's proof is the token; each write is metered at the edge (§10.3).</remarks>
public static class VisitorCartEndpoints
{
    /// <summary>Where the token travels, and never in a path, which a log keeps.</summary>
    public const string HeaderName = "X-Visitor-Cart";

    public static void MapVisitorCartEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/visitor-cart")
            .WithTags("Cart")
            .AllowAnonymous()
            .AddEndpointFilter(NeverStoredAsync);

        group
            .MapPost(
                "/",
                async (
                    OpenVisitorCartCommand command,
                    IDispatcher dispatcher,
                    HttpContext http,
                    CancellationToken ct) =>
                {
                    Result<string> opened = await dispatcher.SendAsync(command, ct);
                    if (opened.IsFailure)
                        return opened.ToHttpResult();

                    CartView cart = await dispatcher.QueryAsync(new GetVisitorCartQuery(KeyOf(opened.Value)), ct);

                    // The one body here with a secret in it, which the edge must not compress (ADR-020).
                    http.Response.Headers.CacheControl = "no-store, no-transform";

                    return Results.Ok(new OpenedVisitorCart(opened.Value, cart));
                })
            .RetrySafe(RetrySafety.Expiring)
            .WithRequestExample(
                new OpenVisitorCartCommand(Guid.Parse("0199b0c4-6f2e-7a31-8c5d-2e4f6a7b8c9d"), 2m, "EUR"))
            .Produces<OpenedVisitorCart>()
            .WithName("OpenVisitorCart");

        group
            .MapGet(
                "/",
                async (
                    [FromHeader(Name = HeaderName)] string? token,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                    Results.Ok(await dispatcher.QueryAsync(new GetVisitorCartQuery(KeyOf(token)), ct)))
            .Produces<CartView>()
            .WithName("GetVisitorCart");

        group
            .MapPut(
                "/lines/{productId:guid}",
                (
                    Guid productId,
                    [FromHeader(Name = HeaderName)] string? token,
                    SetCartLineRequest request,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                    AnswerAsync(
                        dispatcher,
                        token,
                        key => new SetVisitorCartLineCommand(key, productId, request.Quantity, request.Currency),
                        ct))
            // Each sets what it names whole, as the customer's do (ADR-349); and likewise below.
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new SetCartLineRequest(2m, "EUR"))
            .Produces<CartView>()
            .WithName("SetVisitorCartLine");

        group
            .MapDelete(
                "/lines/{productId:guid}",
                (
                    Guid productId,
                    [FromHeader(Name = HeaderName)] string? token,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                    AnswerAsync(dispatcher, token, key => new RemoveVisitorCartLineCommand(key, productId), ct))
            .RetrySafe(RetrySafety.Convergent)
            .Produces<CartView>()
            .WithName("RemoveVisitorCartLine");

        group
            .MapPut(
                "/terms",
                (
                    [FromHeader(Name = HeaderName)] string? token,
                    SetVisitorCartTermsRequest request,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                    AnswerAsync(
                        dispatcher,
                        token,
                        key => new SetVisitorCartTermsCommand(
                            key,
                            request.Currency,
                            request.Codes,
                            request.Destination),
                        ct))
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(
                new SetVisitorCartTermsRequest("EUR", ["SPRING"], new CartDestination("1234 AB", "Sampleton", "NL")))
            .Produces<CartView>()
            .WithName("SetVisitorCartTerms");

        group
            .MapDelete(
                "/",
                (
                    [FromHeader(Name = HeaderName)] string? token,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                    AnswerAsync(dispatcher, token, key => new EmptyVisitorCartCommand(key), ct))
            .RetrySafe(RetrySafety.Convergent)
            .Produces<CartView>()
            .WithName("EmptyVisitorCart");
    }

    /// <summary>The hash is taken here, so that no command and nothing that logs one ever holds the token.</summary>
    internal static VisitorCartKey? KeyOf(string? token) =>
        string.IsNullOrWhiteSpace(token) ? null : VisitorToken.KeyOf(token);

    /// <summary>Read once the change has committed, as a customer's is (§6.3, ADR-347).</summary>
    private static async Task<IResult> AnswerAsync(
        IDispatcher dispatcher,
        string? token,
        Func<VisitorCartKey?, ICommand<Result>> change,
        CancellationToken ct)
    {
        VisitorCartKey? key = KeyOf(token);
        Result changed = await dispatcher.SendAsync(change(key), ct);

        return changed.IsSuccess
            ? Results.Ok(await dispatcher.QueryAsync(new GetVisitorCartQuery(key), ct))
            : changed.ToHttpResult();
    }

    /// <summary>One address answers every visitor, and no bearer token keeps a shared cache out (ADR-350).</summary>
    private static ValueTask<object?> NeverStoredAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";

        return next(context);
    }
}

/// <param name="Token">What names the cart from here on, answered this once and kept by nobody but the client.</param>
public sealed record OpenedVisitorCart(string Token, CartView Cart);

public sealed record SetVisitorCartTermsRequest(
    string Currency,
    IReadOnlyList<string>? Codes = null,
    CartDestination? Destination = null);

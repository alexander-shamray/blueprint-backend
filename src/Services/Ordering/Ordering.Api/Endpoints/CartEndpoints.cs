using Common.Application;
using Common.Web;
using Microsoft.AspNetCore.Mvc;
using Ordering.Application.Carts.AddRunningOut;
using Ordering.Application.Carts.EmptyCart;
using Ordering.Application.Carts.GetCart;
using Ordering.Application.Carts.MergeVisitorCart;
using Ordering.Application.Carts.RemoveCartLine;
using Ordering.Application.Carts.SetCartLine;
using Ordering.Application.Carts.SetCartTerms;
using Ordering.Domain.Carts;

namespace Ordering.Api.Endpoints;

/// <summary>The caller's one cart, at <c>/v1/cart</c>, each change answering with the whole of it (ADR-349).</summary>
/// <remarks>Behind <c>orders:write</c>, reads too: it holds what that caller is about to place (ADR-345).</remarks>
public static class CartEndpoints
{
    public static void MapCartEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/cart")
            .WithTags("Cart")
            .RequireAuthorization(OrderingPermissions.Write);

        group
            .MapGet(
                "/",
                async (IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(await dispatcher.QueryAsync(new GetCartQuery(), ct)))
            .Produces<CartView>()
            .WithName("GetCart");

        group
            .MapPut(
                "/lines/{productId:guid}",
                (Guid productId, SetCartLineRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                    AnswerAsync(
                        dispatcher,
                        new SetCartLineCommand(productId, request.Quantity, request.Currency),
                        ct))
            // Each sets what it names whole, so a repeat finds it so; and likewise below.
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new SetCartLineRequest(2m, "EUR"))
            .Produces<CartView>()
            .WithName("SetCartLine");

        group
            .MapDelete(
                "/lines/{productId:guid}",
                (Guid productId, IDispatcher dispatcher, CancellationToken ct) =>
                    AnswerAsync(dispatcher, new RemoveCartLineCommand(productId), ct))
            .RetrySafe(RetrySafety.Convergent)
            .Produces<CartView>()
            .WithName("RemoveCartLine");

        group
            .MapPut(
                "/terms",
                (SetCartTermsCommand command, IDispatcher dispatcher, CancellationToken ct) =>
                    AnswerAsync(dispatcher, command, ct))
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(
                new SetCartTermsCommand("EUR", ["SPRING"], new CartDestination("1234 AB", "Sampleton", "NL")))
            .Produces<CartView>()
            .WithName("SetCartTerms");

        group
            .MapDelete(
                "/",
                (IDispatcher dispatcher, CancellationToken ct) =>
                    AnswerAsync(dispatcher, new EmptyCartCommand(), ct))
            .RetrySafe(RetrySafety.Convergent)
            .Produces<CartView>()
            .WithName("EmptyCart");

        group
            .MapPost(
                "/merge",
                async (
                    [FromHeader(Name = VisitorCartEndpoints.HeaderName)] string? token,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                {
                    Result<CartLeftOut> merged =
                        await dispatcher.SendAsync(new MergeVisitorCartCommand(VisitorCartEndpoints.KeyOf(token)), ct);
                    if (merged.IsFailure)
                        return merged.ToHttpResult();

                    CartView cart = await dispatcher.QueryAsync(new GetCartQuery(), ct);
                    Guid[] productsLeftOut = [.. merged.Value.Products.Select(p => p.Value)];

                    return Results.Ok(new MergedCart(cart, productsLeftOut, merged.Value.Codes));
                })
            // The visitor's cart goes with the first, so a repeat finds nothing left to fold in (ADR-350).
            .RetrySafe(RetrySafety.Convergent)
            .Produces<MergedCart>()
            .WithName("MergeVisitorCart");

        group
            .MapPost(
                "/running-out",
                async (AddRunningOutCommand command, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<RunningOutAdded> result = await dispatcher.SendAsync(command, ct);
                    if (result.IsFailure)
                        return result.ToHttpResult();

                    CartView cart = await dispatcher.QueryAsync(new GetCartQuery(), ct);
                    Guid[] added = [.. result.Value.Added.Select(p => p.Value)];
                    Guid[] leftOut = [.. result.Value.LeftOut.Select(p => p.Value)];

                    return Results.Ok(new FilledCart(cart, added, leftOut));
                })
            // It adds only what the cart does not hold, which after the first is nothing (ADR-353).
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new AddRunningOutCommand("EUR"))
            .Produces<FilledCart>()
            .WithName("AddRunningOut");
    }

    /// <summary>Read once the change has committed, since pricing may wait on a third party (§6.3, ADR-347).</summary>
    internal static async Task<IResult> AnswerAsync(
        IDispatcher dispatcher,
        ICommand<Result> command,
        CancellationToken ct)
    {
        Result changed = await dispatcher.SendAsync(command, ct);

        return changed.IsSuccess
            ? Results.Ok(await dispatcher.QueryAsync(new GetCartQuery(), ct))
            : changed.ToHttpResult();
    }
}

/// <summary>The product is the path's, so the body is how much of it and what the client shows prices in.</summary>
public sealed record SetCartLineRequest(decimal Quantity, string Currency);

/// <summary>The customer's cart as the merge left it, and what it had no room for (ADR-350).</summary>
public sealed record MergedCart(
    CartView Cart,
    IReadOnlyList<Guid> ProductsLeftOut,
    IReadOnlyList<string> CodesLeftOut);

/// <summary>The cart with what its customer is running out of, and what of that it could not take (ADR-353).</summary>
public sealed record FilledCart(
    CartView Cart,
    IReadOnlyList<Guid> ProductsAdded,
    IReadOnlyList<Guid> ProductsLeftOut);

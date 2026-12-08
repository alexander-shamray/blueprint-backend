using Catalog.Application.Products.ChangePrice;
using Catalog.Application.Products.GetOwnProducts;
using Catalog.Application.Products.GetProduct;
using Catalog.Application.Products.GetProducts;
using Catalog.Application.Products.PublishProduct;
using Catalog.Application.Products.WithdrawProduct;
using Common.Application;
using Common.Web;

namespace Catalog.Api.Endpoints;

/// <summary>
/// One static class per aggregate (ADR-015); the gateway strips <c>/api</c> (§10.2), so routes start at the version.
/// </summary>
public static class ProductEndpoints
{
    public static void MapProductEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/catalog/products")
            .WithTags("Products")
            // Fail closed at the group (§11.4), so a new endpoint arrives unreachable rather than public.
            .RequireAuthorization();

        // Bound straight from the body, since the wire shape and the command are identical primitives.
        group
            .MapPost(
                "/",
                async (PublishProductCommand command, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<Guid> result = await dispatcher.SendAsync(command, ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .WithRequestExample(
                new PublishProductCommand(
                    Guid.Parse("0199b0c4-6f2e-7a31-8c5d-2e4f6a7b8c9d"),
                    "Walnut desk lamp",
                    "uploads/0199b0c4-1a2b-7c3d-8e4f-5a6b7c8d9e0f/0199b0c4-2b3c-7d4e-9f50-6b7c8d9e0f1a.jpg",
                    49.90m,
                    "EUR",
                    "C62",
                    1m,
                    0m))
            .WithName("PublishProduct");

        // §8.4's route: a request record, since the product is the route's and the body carries the rest.
        group
            .MapPut(
                "/{id:guid}/price",
                async (Guid id, ChangePriceRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new ChangePriceCommand(request.CommandId, id, request.Amount, request.Currency),
                        ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            // Built from the route and the body, so no parameter names the command (§8.5).
            .Idempotent<ChangePriceCommand>()
            .WithRequestExample(
                new ChangePriceRequest(Guid.Parse("0199b0c4-8b21-7c53-ae7f-4a6b8c9d0e1f"), 54.90m, "EUR"))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ChangePrice");

        // ADR-074's withdrawal: POST, which catalog-write already routes, and keyed as ChangePrice is.
        group
            .MapPost(
                "/{id:guid}/withdrawal",
                async (Guid id, WithdrawProductRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(new WithdrawProductCommand(request.CommandId, id), ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .Idempotent<WithdrawProductCommand>()
            .WithRequestExample(new WithdrawProductRequest(Guid.Parse("0199b0c4-a1d3-7e64-9f80-5b7c9d0e1f2a")))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("WithdrawProduct");

        // The seller's own products, withdrawn ones included (ADR-074). catalog:write, not a read permission: the
        // caller is whoever publishes, and the subject is the principal, never a parameter (§11.4).
        group
            .MapGet(
                "/mine",
                async (string? cursor, IDispatcher dispatcher, CancellationToken ct, int limit = 20) =>
                {
                    CursorPage<OwnProductDto> page =
                        await dispatcher.QueryAsync(new GetOwnProductsQuery(cursor, limit), ct);

                    return Results.Ok(page);
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .Produces<CursorPage<OwnProductDto>>()
            .WithName("GetOwnProducts");

        // CursorPage, not Result (§6.2), so ToHttpResult has no part here; GetProductsValidator's 400 is thrown.
        group
            .MapGet(
                "/",
                async (
                    string? cursor,
                    string? q,
                    string? sort,
                    IDispatcher dispatcher,
                    CancellationToken ct,
                    int limit = 20) =>
                {
                    CursorPage<ProductSummaryDto> page =
                        await dispatcher.QueryAsync(new GetProductsQuery(cursor, limit, q, sort), ct);

                    return Results.Ok(page);
                })
            // Anonymous, as §10.2's catalog-public route specifies, and stated because the group fails closed.
            .AllowAnonymous()
            .WithName("GetProducts");

        // The listing's row and its anonymity (§6.5, §10.2); the metadata is what puts the 404 in the document.
        group
            .MapGet(
                "/{id:guid}",
                async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<ProductSummaryDto> result = await dispatcher.QueryAsync(new GetProductQuery(id), ct);

                    return result.ToHttpResult();
                })
            .AllowAnonymous()
            .Produces<ProductSummaryDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetProduct");
    }
}

// decimal? for the reason ChangePriceCommand gives: `{}` must be a 400, not a free product.
public sealed record ChangePriceRequest(Guid CommandId, decimal? Amount, string Currency);

// The product is the route's, so the body carries the key alone.
public sealed record WithdrawProductRequest(Guid CommandId);

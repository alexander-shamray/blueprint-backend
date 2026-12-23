using Catalog.Application.Products.CategoriseProduct;
using Catalog.Application.Products.ChangePrice;
using Catalog.Application.Products.DraftProduct;
using Catalog.Application.Products.GetOwnProduct;
using Catalog.Application.Products.GetOwnProducts;
using Catalog.Application.Products.GetProduct;
using Catalog.Application.Products.GetProductSuggestions;
using Catalog.Application.Products.GetProducts;
using Catalog.Application.Products.IdentifyProduct;
using Catalog.Application.Products.PublishDraft;
using Catalog.Application.Products.PublishProduct;
using Catalog.Application.Products.SetAttributes;
using Catalog.Application.Products.SetGallery;
using Catalog.Application.Products.SetShelfLifeMargin;
using Catalog.Application.Products.SetSuspension;
using Catalog.Application.Products.SetTaxCategory;
using Catalog.Application.Products.SetText;
using Catalog.Application.Products.WithdrawProduct;
using Catalog.Domain.Products;
using Common.Application;
using Common.Web;

namespace Catalog.Api.Endpoints;

/// <summary>
/// One static class per aggregate (ADR-015); the gateway strips <c>/api</c> (§10.2), so routes start at the version.
/// </summary>
public static class ProductEndpoints
{
    private static readonly string[] SampleBarcodes = ["4006381333931"];

    // One image the gallery holds, kept, and one upload, attached after it.
    private static readonly string[] SampleGallery =
    [
        "products/0199b0c4-2e3a-7b9f-8e68-a68ba2b33435/0199b0c4-3f4b-7cae-9f79-b79cb3c44546.jpg",
        "uploads/0199b0c4-2e3a-7b9f-8e68-a68ba2b33435/0199b0c4-405c-7dbf-8a8a-c8adc4d55657.webp"
    ];

    private static readonly LocalisationInput[] SampleLocalisations =
        [new("de-DE", "Schreibtischlampe aus Nussbaum")];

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
                    0m,
                    SampleBarcodes,
                    "LAMP DESK WALNUT 40W",
                    0,
                    "A desk lamp on a turned walnut base.\nTakes one E27 bulb, not included.",
                    SampleLocalisations,
                    "standard"))
            .WithName("PublishProduct");

        // ADR-293's draft, which PUT price, identifiers and the margin then complete before its publication below.
        group
            .MapPost(
                "/drafts",
                async (DraftProductCommand command, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<Guid> result = await dispatcher.SendAsync(command, ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .WithRequestExample(
                new DraftProductCommand(Guid.Parse("0199b0c4-d6a8-7197-8cb3-8e0f2a3b4c5d"), "Walnut desk lamp"))
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("DraftProduct");

        // POST, keyed as the withdrawal is: a draft is published once (ADR-293).
        group
            .MapPost(
                "/{id:guid}/publication",
                async (Guid id, PublishDraftRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(new PublishDraftCommand(request.CommandId, id), ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .Idempotent<PublishDraftCommand>()
            .WithRequestExample(new PublishDraftRequest(Guid.Parse("0199b0c4-e7b9-72a8-9dc4-9f1a3b4c5d6e")))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("PublishDraft");

        // ADR-291's two flags, one route each (ADR-293), so neither side's request can reach the other's flag; the
        // operator's is catalog:admin's alone (ADR-301).
        MapSuspension(group, "source", SuspensionSide.Source, CatalogPermissions.Write, "SetSourceSuspension");
        MapSuspension(group, "operator", SuspensionSide.Operator, CatalogPermissions.Admin, "SetOperatorSuspension");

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

        // ADR-283's identifiers, each member whole, so a caller starts from the own read below.
        group
            .MapPut(
                "/{id:guid}/identifiers",
                async (Guid id, IdentifyProductRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new IdentifyProductCommand(
                            request.CommandId,
                            id,
                            request.ExternalId,
                            request.AccountingName,
                            request.Barcodes),
                        ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .Idempotent<IdentifyProductCommand>()
            .WithRequestExample(
                new IdentifyProductRequest(
                    Guid.Parse("0199b0c4-b3e5-7f75-8a91-6c8d0e1f2a3b"),
                    "000-1742",
                    "LAMP DESK WALNUT 40W",
                    SampleBarcodes))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("IdentifyProduct");

        group
            .MapPut(
                "/{id:guid}/minimum-remaining-shelf-life",
                async (Guid id, SetShelfLifeMarginRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new SetShelfLifeMarginCommand(request.CommandId, id, request.Days),
                        ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .Idempotent<SetShelfLifeMarginCommand>()
            .WithRequestExample(
                new SetShelfLifeMarginRequest(Guid.Parse("0199b0c4-c5f7-7086-9ba2-7d9e1f2a3b4c"), 5))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("SetShelfLifeMargin");

        // ADR-340's category, a draft's as often as it changes and a published product's once.
        group
            .MapPut(
                "/{id:guid}/tax-category",
                async (Guid id, SetTaxCategoryRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new SetTaxCategoryCommand(request.CommandId, id, request.TaxCategory),
                        ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .Idempotent<SetTaxCategoryCommand>()
            .WithRequestExample(
                new SetTaxCategoryRequest(Guid.Parse("0199b0c4-3b4c-7d5e-9f60-718293a4b5c6"), "standard"))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("SetTaxCategory");

        // ADR-295's attributes, each member whole as the identifiers' are; a draft's as well as a published one's.
        group
            .MapPut(
                "/{id:guid}/attributes",
                async (Guid id, SetAttributesRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new SetAttributesCommand(
                            request.CommandId,
                            id,
                            request.Brand,
                            request.Composition,
                            request.NetContentAmount,
                            request.NetContentUnit,
                            request.ShelfLifeDays),
                        ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .Idempotent<SetAttributesCommand>()
            .WithRequestExample(
                new SetAttributesRequest(
                    Guid.Parse("0199b0c4-d9fb-7c4a-8f13-b13c5d6e7f80"),
                    "Hollow Oak",
                    "Turned walnut, brass, cotton-braided cable.",
                    1.8m,
                    "KGM",
                    null))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("SetAttributes");

        // ADR-304's text, each member whole; a draft's as well as a published one's, and a bound one's (ADR-283).
        group
            .MapPut(
                "/{id:guid}/text",
                async (Guid id, SetTextRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new SetTextCommand(
                            request.CommandId,
                            id,
                            request.Name,
                            request.Description,
                            request.Localisations),
                        ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .Idempotent<SetTextCommand>()
            .WithRequestExample(
                new SetTextRequest(
                    Guid.Parse("0199b0c4-2a3b-7c4d-8e5f-60718293a4b5"),
                    "Walnut desk lamp",
                    "Turned walnut on a brass stem.",
                    SampleLocalisations))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("SetText");

        // ADR-300's gallery, whole and in order, each entry an upload's key or one the gallery already holds.
        group
            .MapPut(
                "/{id:guid}/gallery",
                async (Guid id, SetGalleryRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new SetGalleryCommand(request.CommandId, id, request.ImageKeys),
                        ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .Idempotent<SetGalleryCommand>()
            .WithRequestExample(
                new SetGalleryRequest(Guid.Parse("0199b0c4-1d2f-7a8e-9d57-f57a91a22324"), SampleGallery))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("SetGallery");

        // ADR-298's category, a draft's as well as a published one's; null takes the product out of every category.
        group
            .MapPut(
                "/{id:guid}/category",
                async (Guid id, CategoriseProductRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new CategoriseProductCommand(request.CommandId, id, request.CategoryId),
                        ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .Idempotent<CategoriseProductCommand>()
            .WithRequestExample(
                new CategoriseProductRequest(
                    Guid.Parse("0199b0c4-0c1e-7f7d-9c46-e46f80911213"),
                    Guid.Parse("0199b0c4-eafc-7d5b-9a24-c24d6e7f8091")))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("CategoriseProduct");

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

        // Under /mine and not /{id}: it names a caller, so the gateway holds it to catalog-own's policy (§10.2).
        group
            .MapGet(
                "/mine/{id:guid}",
                async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<OwnProductDetailDto> result = await dispatcher.QueryAsync(new GetOwnProductQuery(id), ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Write)
            .Produces<OwnProductDetailDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetOwnProduct");

        // ProductListPage, not Result (§6.2), so ToHttpResult has no part here; GetProductsValidator's 400 is thrown.
        group
            .MapGet(
                "/",
                async (
                    string? cursor,
                    string? q,
                    string? sort,
                    Guid? category,
                    string? locale,
                    IDispatcher dispatcher,
                    CancellationToken ct,
                    int limit = 20) =>
                {
                    ProductListPage page = await dispatcher.QueryAsync(
                        new GetProductsQuery(cursor, limit, q, sort, category, locale),
                        ct);

                    return Results.Ok(page);
                })
            // Anonymous, as §10.2's catalog-public route specifies, and stated because the group fails closed.
            .AllowAnonymous()
            .WithName("GetProducts");

        // ADR-312's names for what a shopper has typed so far, anonymous on the listing's own route (§10.2). An
        // omitted limit arrives null rather than as a default, which would compile a delegate type into the global
        // namespace, past what §4.2's exemption for the composition root covers.
        group
            .MapGet(
                "/suggestions",
                async (string? q, int? limit, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    ProductSuggestionsDto suggestions =
                        await dispatcher.QueryAsync(new GetProductSuggestionsQuery(q, limit), ct);

                    return Results.Ok(suggestions);
                })
            .AllowAnonymous()
            .Produces<ProductSuggestionsDto>()
            .WithName("GetProductSuggestions");

        // The listing's row with the product's text (ADR-284), and its anonymity (§6.5, §10.2); the metadata is what
        // puts the 404 in the document.
        group
            .MapGet(
                "/{id:guid}",
                async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<ProductPageDto> result = await dispatcher.QueryAsync(new GetProductQuery(id), ct);

                    return result.ToHttpResult();
                })
            .AllowAnonymous()
            .Produces<ProductPageDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetProduct");
    }

    private static void MapSuspension(
        RouteGroupBuilder group,
        string route,
        SuspensionSide side,
        string permission,
        string name) =>
        group
            .MapPut(
                $"/{{id:guid}}/suspensions/{route}",
                async (Guid id, SetSuspensionRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new SetSuspensionCommand(request.CommandId, id, side, request.Suspended),
                        ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(permission)
            .Idempotent<SetSuspensionCommand>()
            .WithRequestExample(new SetSuspensionRequest(Guid.Parse("0199b0c4-f8ca-73b9-8ed5-a02b4c5d6e7f"), true))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName(name);
}

// decimal? for the reason ChangePriceCommand gives: `{}` must be a 400, not a free product.
public sealed record ChangePriceRequest(Guid CommandId, decimal? Amount, string Currency);

// Nullable for the reason IdentifyProductCommand gives: an omitted set must be a 400, not an empty one.
public sealed record IdentifyProductRequest(
    Guid CommandId,
    string? ExternalId,
    string? AccountingName,
    IReadOnlyList<string>? Barcodes);

// int? for the same reason: `{}` must be a 400, not a margin of none.
public sealed record SetShelfLifeMarginRequest(Guid CommandId, int? Days);

// Nullable for the reason SetTaxCategoryCommand gives: `{}` must be a 400.
public sealed record SetTaxCategoryRequest(Guid CommandId, string? TaxCategory);

// Every member optional, since a null clears it (ADR-295).
public sealed record SetAttributesRequest(
    Guid CommandId,
    string? Brand,
    string? Composition,
    decimal? NetContentAmount,
    string? NetContentUnit,
    int? ShelfLifeDays);

// Nullable for the reason SetTextCommand gives: an omitted list must be a 400, not every localisation removed.
public sealed record SetTextRequest(
    Guid CommandId,
    string Name,
    string? Description,
    IReadOnlyList<LocalisationInput>? Localisations);

// Nullable for the reason SetGalleryCommand gives: an omitted gallery must be a 400, not an empty one.
public sealed record SetGalleryRequest(Guid CommandId, IReadOnlyList<string>? ImageKeys);

// A null category is a request to take the product out of every one (ADR-298).
public sealed record CategoriseProductRequest(Guid CommandId, Guid? CategoryId);

// The product is the route's, so the body carries the key alone.
public sealed record WithdrawProductRequest(Guid CommandId);

// The same again for the draft's publication.
public sealed record PublishDraftRequest(Guid CommandId);

// bool? for the reason SetSuspensionCommand gives: `{}` must be a 400, not a lifted suspension.
public sealed record SetSuspensionRequest(Guid CommandId, bool? Suspended);

using Catalog.Application.Categories.CreateCategory;
using Catalog.Application.Categories.GetCategories;
using Catalog.Application.Categories.LocaliseCategory;
using Common.Application;
using Common.Web;

namespace Catalog.Api.Endpoints;

/// <summary>
/// The category tree's endpoints (ADR-298), one static class per aggregate (ADR-015); the gateway's catalog-public
/// and catalog-write routes already match both, by method.
/// </summary>
public static class CategoryEndpoints
{
    private static readonly CategoryLocalisationInput[] SampleLocalisations = [new("de-DE", "Schreibtischlampen")];

    public static void MapCategoryEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/catalog/categories")
            .WithTags("Categories")
            // Fail closed at the group (§11.4), so a new endpoint arrives unreachable rather than public.
            .RequireAuthorization();

        // The operator's, not a seller's: every seller places products in the one tree.
        group
            .MapPost(
                "/",
                async (CreateCategoryCommand command, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<Guid> result = await dispatcher.SendAsync(command, ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Admin)
            .WithRequestExample(
                new CreateCategoryCommand(
                    Guid.Parse("0199b0c4-eafc-7d5b-9a24-c24d6e7f8091"),
                    "Desk lamps",
                    Guid.Parse("0199b0c4-fb0d-7e6c-8b35-d35e7f809102")))
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("CreateCategory");

        // ADR-377's names per locale, whole, under the permission that creates a category.
        group
            .MapPut(
                "/{id:guid}/localisations",
                async (Guid id, LocaliseCategoryRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new LocaliseCategoryCommand(request.CommandId, id, request.Localisations),
                        ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(CatalogPermissions.Admin)
            .Idempotent<LocaliseCategoryCommand>()
            .WithRequestExample(
                new LocaliseCategoryRequest(
                    Guid.Parse("0199b0c4-1f2a-7b3c-8d4e-5f60718293a4"),
                    SampleLocalisations))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("LocaliseCategory");

        // The whole tree, read whole: Category.MaxCategories bounds it, so it is not paged (ADR-298).
        group
            .MapGet(
                "/",
                async (string? locale, IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(await dispatcher.QueryAsync(new GetCategoriesQuery(locale), ct)))
            // Anonymous, as the listing it narrows is (§10.2), and stated because the group fails closed.
            .AllowAnonymous()
            .Produces<IReadOnlyList<CategoryDto>>()
            .WithName("GetCategories");
    }
}

// Nullable for the reason LocaliseCategoryCommand gives: an omitted list must be a 400, not every one removed.
public sealed record LocaliseCategoryRequest(Guid CommandId, IReadOnlyList<CategoryLocalisationInput>? Localisations);

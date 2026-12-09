using Catalog.Application.Categories.CreateCategory;
using Catalog.Application.Categories.GetCategories;
using Common.Application;
using Common.Web;

namespace Catalog.Api.Endpoints;

/// <summary>
/// The category tree's endpoints (ADR-298), one static class per aggregate (ADR-015); the gateway's catalog-public
/// and catalog-write routes already match both, by method.
/// </summary>
public static class CategoryEndpoints
{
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

        // The whole tree, read whole: Category.MaxCategories bounds it, so it is not paged (ADR-298).
        group
            .MapGet(
                "/",
                async (IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(await dispatcher.QueryAsync(new GetCategoriesQuery(), ct)))
            // Anonymous, as the listing it narrows is (§10.2), and stated because the group fails closed.
            .AllowAnonymous()
            .Produces<IReadOnlyList<CategoryDto>>()
            .WithName("GetCategories");
    }
}

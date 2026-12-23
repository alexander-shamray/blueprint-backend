using System.Net;
using System.Net.Http.Json;
using Catalog.TestSupport;
using Shouldly;
using Xunit;

namespace Catalog.Api.Tests;

/// <summary>ADR-298 over HTTP: the operator keeps the tree, anyone reads it, a seller places products in it.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class CategoryEndpointsTests(ServiceFixture fixture) : IAsyncLifetime
{
    private readonly Guid _seller = Guid.CreateVersion7();

    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _client = fixture.Factory.CreateClient();
        await fixture.ResetAsync();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed record CategoryBody(Guid CategoryId, string Name, Guid? ParentId);

    private sealed record PerMeasureBody(decimal Amount, string Currency, string Per);

    private sealed record RowBody(Guid ProductId, string Name, PerMeasureBody? PricePerKilogramOrLitre);

    private sealed record ListingBody(List<RowBody> Items, string? NextCursor);

    private sealed record PageBody(Guid ProductId, Guid? CategoryId);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object body, string permission)
    {
        using HttpRequestMessage request = new(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add(TestAuthHandler.UserHeader, _seller.ToString());
        request.Headers.Add(TestAuthHandler.PermissionsHeader, permission);

        return await _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private Task<HttpResponseMessage> CreateAsync(string name, Guid? parentId, string permission) =>
        SendAsync(
            HttpMethod.Post,
            "/v1/catalog/categories",
            new { CommandId = Guid.CreateVersion7(), Name = name, ParentId = parentId },
            permission);

    private async Task<Guid> CreatedAsync(string name, Guid? parentId = null)
    {
        HttpResponseMessage created = await CreateAsync(name, parentId, CatalogPermissions.Admin);
        created.StatusCode.ShouldBe(HttpStatusCode.OK);

        return await created.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
    }

    private async Task<Guid> PublishedAsync(string name)
    {
        HttpResponseMessage published = await SendAsync(
            HttpMethod.Post,
            "/v1/catalog/products",
            new { CommandId = Guid.CreateVersion7(), Name = name, Amount = 10m, Currency = "EUR" },
            CatalogPermissions.Write);

        return await published.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
    }

    private Task<HttpResponseMessage> CategoriseAsync(Guid productId, Guid? categoryId) =>
        SendAsync(
            HttpMethod.Put,
            $"/v1/catalog/products/{productId}/category",
            new { CommandId = Guid.CreateVersion7(), CategoryId = categoryId },
            CatalogPermissions.Write);

    [Fact]
    public async Task The_operator_adds_a_category_a_seller_may_not_and_anyone_reads_the_tree()
    {
        (await CreateAsync("Lighting", null, CatalogPermissions.Write)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        Guid lighting = await CreatedAsync("Lighting");
        Guid lamps = await CreatedAsync("Desk lamps", lighting);

        // Anonymous, as the listing it narrows is (§10.2).
        List<CategoryBody>? tree = await _client.GetFromJsonAsync<List<CategoryBody>>(
            "/v1/catalog/categories",
            TestContext.Current.CancellationToken);
        tree.ShouldBe([new CategoryBody(lamps, "Desk lamps", lighting), new CategoryBody(lighting, "Lighting", null)]);
    }

    private Task<HttpResponseMessage> LocaliseAsync(Guid categoryId, object body, string permission) =>
        SendAsync(HttpMethod.Put, $"/v1/catalog/categories/{categoryId}/localisations", body, permission);

    [Fact]
    public async Task The_operator_names_a_category_per_locale_and_anyone_reads_the_tree_in_one()
    {
        Guid lighting = await CreatedAsync("Lighting");
        object body = new
        {
            CommandId = Guid.CreateVersion7(),
            Localisations = new[] { new { Locale = "de", Name = "Beleuchtung" } }
        };

        (await LocaliseAsync(lighting, body, CatalogPermissions.Write)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await LocaliseAsync(lighting, body, CatalogPermissions.Admin)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        List<CategoryBody>? tree = await _client.GetFromJsonAsync<List<CategoryBody>>(
            "/v1/catalog/categories?locale=de-AT",
            TestContext.Current.CancellationToken);
        tree.ShouldBe([new CategoryBody(lighting, "Beleuchtung", null)]);
    }

    [Fact]
    public async Task Localising_an_unknown_category_is_a_404_and_an_omitted_list_a_400()
    {
        Guid lighting = await CreatedAsync("Lighting");
        object empty = new { CommandId = Guid.CreateVersion7(), Localisations = Array.Empty<object>() };
        object omitted = new { CommandId = Guid.CreateVersion7() };

        (await LocaliseAsync(Guid.CreateVersion7(), empty, CatalogPermissions.Admin))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await LocaliseAsync(lighting, omitted, CatalogPermissions.Admin))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_listing_is_read_in_a_locale_and_one_too_long_is_a_400()
    {
        HttpResponseMessage published = await SendAsync(
            HttpMethod.Post,
            "/v1/catalog/products",
            new
            {
                CommandId = Guid.CreateVersion7(),
                Name = "Walnut desk lamp",
                Amount = 10m,
                Currency = "EUR",
                Localisations = new[] { new { Locale = "de", Name = "Schreibtischlampe" } }
            },
            CatalogPermissions.Write);
        published.StatusCode.ShouldBe(HttpStatusCode.OK);

        ListingBody? listing = await _client.GetFromJsonAsync<ListingBody>(
            "/v1/catalog/products?locale=de-DE",
            TestContext.Current.CancellationToken);
        listing.ShouldNotBeNull().Items.ShouldHaveSingleItem().Name.ShouldBe("Schreibtischlampe");
        (await _client.GetAsync(
                $"/v1/catalog/products?locale={new string('d', 36)}",
                TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_sibling_s_name_again_is_a_422_that_names_the_rule()
    {
        await CreatedAsync("Lighting");

        HttpResponseMessage response = await CreateAsync("Lighting", null, CatalogPermissions.Admin);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldContain("\"code\":\"category.name_taken\"");
    }

    [Fact]
    public async Task A_placed_product_lists_under_its_category_s_ancestors_and_its_page_names_the_category()
    {
        Guid lighting = await CreatedAsync("Lighting");
        Guid lamps = await CreatedAsync("Desk lamps", lighting);
        Guid placed = await PublishedAsync("Walnut desk lamp");
        await PublishedAsync("Oak chair");

        (await CategoriseAsync(placed, lamps)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        ListingBody? listing = await _client.GetFromJsonAsync<ListingBody>(
            $"/v1/catalog/products?category={lighting}",
            TestContext.Current.CancellationToken);
        listing.ShouldNotBeNull().Items.Select(i => i.ProductId).ShouldBe([placed]);
        (await _client.GetFromJsonAsync<PageBody>(
                $"/v1/catalog/products/{placed}",
                TestContext.Current.CancellationToken))
            .ShouldBe(new PageBody(placed, lamps));
    }

    [Fact]
    public async Task An_unknown_category_is_a_422_and_an_empty_one_a_400()
    {
        Guid productId = await PublishedAsync("Walnut desk lamp");

        HttpResponseMessage unknown = await CategoriseAsync(productId, Guid.CreateVersion7());
        unknown.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await unknown.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldContain("\"code\":\"product.category_not_found\"");

        (await CategoriseAsync(productId, Guid.Empty)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await _client.GetAsync($"/v1/catalog/products?category={Guid.Empty}", TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}

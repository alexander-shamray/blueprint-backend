// Removed with: Catalog
using System.Net;
using Shouldly;
using Xunit;

namespace Gateway.Api.Tests;

/// <summary>Catalog's routes, §10.2's prefix strip shown on one of them.</summary>
public sealed partial class ProxiedRouteTests
{
    [Fact]
    public async Task The_service_receives_the_path_with_the_namespace_prefix_removed()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response =
            await client.GetAsync("/api/v1/catalog/products", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // The last path: the stub is a class fixture, and another test sends this same path.
        stub.ReceivedPaths.Last().ShouldBe("/v1/catalog/products");
    }

    /// <summary>A product's deep link is under the same catch-all and the same anonymous pair (§10.2).</summary>
    [Fact]
    public async Task An_anonymous_get_of_one_product_reaches_catalog_public()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();
        var productId = Guid.CreateVersion7();

        HttpResponseMessage response = await client.GetAsync(
            $"/api/v1/catalog/products/{productId}",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe($"/v1/catalog/products/{productId}");
    }

    /// <summary>The public route names the reserved <c>anonymous</c>, so §11.4's fallback never reaches it.</summary>
    [Fact]
    public async Task The_public_route_forwards_a_caller_carrying_no_token()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response =
            await client.GetAsync("/api/v1/catalog/products", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    /// <summary>Reaching the stub shows <c>catalog-write</c> matched and admitted it (§10.2).</summary>
    [Fact]
    public async Task An_authenticated_post_reaches_catalog_write()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        using HttpRequestMessage request = new(HttpMethod.Post, "/api/v1/catalog/products");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe("/v1/catalog/products");
    }

    /// <summary>A price change is a PUT (§8.4), so <c>catalog-write</c> admits the verb as well as POST.</summary>
    [Fact]
    public async Task An_authenticated_put_reaches_catalog_write()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();
        var productId = Guid.CreateVersion7();

        using HttpRequestMessage request = new(HttpMethod.Put, $"/api/v1/catalog/products/{productId}/price");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe($"/v1/catalog/products/{productId}/price");
    }

    /// <summary>A withdrawal is a POST under a product (ADR-074), so <c>catalog-write</c> admits it.</summary>
    [Fact]
    public async Task An_authenticated_withdrawal_reaches_catalog_write()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();
        var productId = Guid.CreateVersion7();

        using HttpRequestMessage request = new(HttpMethod.Post, $"/api/v1/catalog/products/{productId}/withdrawal");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe($"/v1/catalog/products/{productId}/withdrawal");
    }

    /// <summary>A seller's own products reach Catalog through <c>catalog-own</c> (ADR-074, ADR-283).</summary>
    [Theory]
    [InlineData("/v1/catalog/products/mine")]
    [InlineData("/v1/catalog/products/mine/0199b0c4-6f2e-7a31-8c5d-2e4f6a7b8c9d")]
    public async Task An_authenticated_get_of_an_own_read_reaches_catalog_own(string path)
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        using HttpRequestMessage request = new(HttpMethod.Get, $"/api{path}");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe(path);
    }

    /// <summary>
    /// An own read names a caller, so it is <c>catalog-own</c>'s <c>authenticated</c> and not the public
    /// route's catch-all that answers an anonymous GET of it (ADR-074, §11.4).
    /// </summary>
    [Theory]
    [InlineData("/api/v1/catalog/products/mine")]
    [InlineData("/api/v1/catalog/products/mine/0199b0c4-6f2e-7a31-8c5d-2e4f6a7b8c9d")]
    public async Task An_anonymous_get_of_an_own_read_is_refused_at_the_edge(string path)
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        int before = stub.ReceivedPaths.Count;

        HttpResponseMessage response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        stub.ReceivedPaths.Count.ShouldBe(before);
    }

    /// <summary><c>catalog-write</c> is <c>authenticated</c>, so an anonymous POST reaches nothing (§11.4).</summary>
    [Fact]
    public async Task An_anonymous_post_to_catalog_write_is_refused()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        int before = stub.ReceivedPaths.Count;

        HttpResponseMessage response = await client.PostAsync(
            "/api/v1/catalog/products",
            content: null,
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        stub.ReceivedPaths.Count.ShouldBe(before);
    }

    /// <summary>DELETE names neither catalog route, so routing answers an authenticated caller 405 (§10.2).</summary>
    /// <remarks>
    /// The anonymous half is <see cref="A_wrong_method_is_challenged_before_it_is_refused"/> (ADR-030).
    /// </remarks>
    [Fact]
    public async Task The_catalog_namespace_matches_no_method_but_get_post_and_put()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        // Counted, since the stub is a class fixture and other tests send this same path.
        int before = stub.ReceivedPaths.Count;

        using HttpRequestMessage request =
            new(HttpMethod.Delete, "/api/v1/catalog/products");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response =
            await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);

        // A 405 minted by the service would read identically, so nothing may reach a destination.
        stub.ReceivedPaths.Count.ShouldBe(before);
    }

    /// <summary>The same without a caller, which §11.4's fallback policy challenges before routing's 405.</summary>
    [Fact]
    public async Task A_wrong_method_is_challenged_before_it_is_refused()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        int before = stub.ReceivedPaths.Count;

        HttpResponseMessage response = await client.DeleteAsync(
            "/api/v1/catalog/products",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        stub.ReceivedPaths.Count.ShouldBe(before);
    }
}

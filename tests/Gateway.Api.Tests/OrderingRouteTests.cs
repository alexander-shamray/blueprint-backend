// Removed with: Ordering
using System.Net;
using Shouldly;
using Xunit;

namespace Gateway.Api.Tests;

/// <summary>Ordering's routes (§10.2), driven through the forwarder to a stub.</summary>
public sealed class OrderingRouteTests(StubDestination stub) : IClassFixture<StubDestination>
{
    private const string VisitorCart = "/api/v1/visitor-cart";

    /// <summary>ADR-330: the packing workspace is Ordering's, under a permission no customer holds.</summary>
    [Theory]
    [InlineData("GET", "/orders")]
    [InlineData("DELETE", "/orders/018f4c2e-0000-7000-8000-000000000002/claim")]
    [InlineData("POST", "/orders/018f4c2e-0000-7000-8000-000000000002/packed")]
    [InlineData("GET", "/products")]
    public async Task The_packing_route_forwards_to_ordering_for_a_holder_of_orders_fulfil_alone(
        string method,
        string suffix)
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();
        string path = $"/v1/packing{suffix}";

        int before = stub.ReceivedPaths.Count;
        using HttpRequestMessage customer = new(new HttpMethod(method), $"/api{path}");
        customer.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");
        customer.Headers.Add(TestAuthHandler.PermissionsHeader, "orders:write orders:list");

        (await client.SendAsync(customer, TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        stub.ReceivedPaths.Count.ShouldBe(before);

        using HttpRequestMessage packer = new(new HttpMethod(method), $"/api{path}");
        packer.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");
        packer.Headers.Add(TestAuthHandler.PermissionsHeader, GatewayPermissions.OrdersFulfil);

        (await client.SendAsync(packer, TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe(path);
    }

    /// <summary>Opening a visitor's cart has a count of its own, and no spelling of its path escapes it (ADR-350).
    /// </summary>
    [Fact]
    public async Task An_address_opens_so_many_visitor_carts_and_still_changes_the_ones_it_has()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int openings = new GatewayRateLimitOptions().VisitorCartPermitLimit;

        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        for (int i = 0; i < openings; i++)
            (await OpenAsync(VisitorCart)).ShouldBe(HttpStatusCode.NoContent);

        (await OpenAsync(VisitorCart)).ShouldBe(HttpStatusCode.TooManyRequests);
        (await OpenAsync(VisitorCart + "/")).ShouldBe(HttpStatusCode.TooManyRequests);

        // No route takes it, and what matches nothing is challenged (§11.4).
        int received = stub.ReceivedPaths.Count;
        (await OpenAsync(VisitorCart + "//")).ShouldNotBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Count.ShouldBe(received);

        (await client.GetAsync(VisitorCart, ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PutAsync($"{VisitorCart}/lines/018f4c2e", null, ct)).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);

        async Task<HttpStatusCode> OpenAsync(string path) => (await client.PostAsync(path, null, ct)).StatusCode;
    }

    /// <summary>A change of the terms may try a discount code, so it has a count of its own (ADR-429).</summary>
    [Fact]
    public async Task An_address_changes_so_many_terms_and_still_changes_the_lines()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int changes = new GatewayRateLimitOptions().VisitorCartTermsPermitLimit;

        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        for (int i = 0; i < changes; i++)
            (await PutAsync("/terms")).ShouldBe(HttpStatusCode.NoContent);

        (await PutAsync("/terms")).ShouldBe(HttpStatusCode.TooManyRequests);
        (await PutAsync("/terms/")).ShouldBe(HttpStatusCode.TooManyRequests);
        (await PutAsync("/TERMS")).ShouldBe(HttpStatusCode.TooManyRequests);
        (await PutAsync("/%74erms")).ShouldBe(HttpStatusCode.TooManyRequests);
        (await PutAsync("/lines/018f4c2e")).ShouldBe(HttpStatusCode.NoContent);

        async Task<HttpStatusCode> PutAsync(string path) =>
            (await client.PutAsync(VisitorCart + path, null, ct)).StatusCode;
    }
}

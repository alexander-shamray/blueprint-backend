using System.Net;
using Shouldly;
using Xunit;

namespace Gateway.Api.Tests;

/// <summary>The routes driven through the forwarder to a stub, which observes §10.2's prefix strip.</summary>
public sealed class ProxiedRouteTests(StubDestination stub) : IClassFixture<StubDestination>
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

    [Fact]
    public async Task The_bff_namespace_strips_bff_rather_than_api()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        using HttpRequestMessage request = new(HttpMethod.Get, "/bff/v1/orders");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe("/v1/orders");
    }

    /// <summary>The BFF's health endpoints share its port, so only its API is routed (§10.2).</summary>
    [Theory]
    [InlineData("/bff/health/ready")]
    [InlineData("/bff/health/live")]
    [InlineData("/bff/health/startup")]
    [InlineData("/bff/dashboard")]
    public async Task A_signed_in_caller_reaches_nothing_of_the_bff_outside_its_api(string path)
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();
        int before = stub.ReceivedPaths.Count;

        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        stub.ReceivedPaths.Count.ShouldBe(before);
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

    /// <summary>The positive half: a policy refusing everybody passes every negative test (§11.4).</summary>
    [Fact]
    public async Task The_admin_route_admits_a_caller_holding_the_permission()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        using HttpRequestMessage request = new(HttpMethod.Get, "/api/v1/inventory/stock");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");
        request.Headers.Add(TestAuthHandler.PermissionsHeader, GatewayPermissions.InventoryAdmin);

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    /// <summary>The path, not only the status, since the 403 half is answered before YARP forwards anything.</summary>
    [Fact]
    public async Task The_payments_admin_route_forwards_the_stripped_path_to_its_cluster()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        Guid order = Guid.CreateVersion7();

        using HttpRequestMessage request = new(HttpMethod.Get, $"/api/v1/payments/{order}");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");
        request.Headers.Add(TestAuthHandler.PermissionsHeader, GatewayPermissions.PaymentsAdmin);

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // The order id is fresh, so no other test can have put this path in the stub's log.
        stub.ReceivedPaths.Last().ShouldBe($"/v1/payments/{order}");
    }

    /// <summary>A customer holds no permission, so the action read is not <c>payments-admin</c>'s (ADR-235).</summary>
    [Fact]
    public async Task An_authenticated_get_of_a_payment_action_reaches_payments_action()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        Guid order = Guid.CreateVersion7();

        using HttpRequestMessage request = new(HttpMethod.Get, $"/api/v1/payments/{order}/action");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe($"/v1/payments/{order}/action");
    }

    [Fact]
    public async Task An_anonymous_get_of_a_payment_action_is_refused_at_the_edge()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        int before = stub.ReceivedPaths.Count;

        HttpResponseMessage response = await client.GetAsync(
            $"/api/v1/payments/{Guid.CreateVersion7()}/action",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        stub.ReceivedPaths.Count.ShouldBe(before);
    }

    /// <summary>What a customer may choose is no <c>payments-admin</c> read either.</summary>
    [Fact]
    public async Task The_payment_channels_are_read_by_whoever_is_signed_in_and_nobody_else()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();
        int before = stub.ReceivedPaths.Count;

        HttpResponseMessage anonymous = await client.GetAsync(
            "/api/v1/payments/channels",
            TestContext.Current.CancellationToken);

        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        stub.ReceivedPaths.Count.ShouldBe(before);

        using HttpRequestMessage request = new(HttpMethod.Get, "/api/v1/payments/channels");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe("/v1/payments/channels");
    }

    /// <summary>The action route is one path and one method, so nothing else under the group rides it.</summary>
    [Theory]
    [InlineData("GET", "")]
    [InlineData("GET", "/action/more")]
    public async Task Everything_else_under_payments_still_asks_for_the_permission(string method, string suffix)
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        int before = stub.ReceivedPaths.Count;

        using HttpRequestMessage request = new(
            new HttpMethod(method),
            $"/api/v1/payments/{Guid.CreateVersion7()}{suffix}");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        stub.ReceivedPaths.Count.ShouldBe(before);
    }

    /// <summary>ADR-258: an operator's refund is the one write under Payments the edge forwards.</summary>
    [Fact]
    public async Task An_admin_post_of_a_refund_reaches_payments_refund()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        Guid order = Guid.CreateVersion7();

        using HttpRequestMessage request = new(HttpMethod.Post, $"/api/v1/payments/{order}/refunds");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");
        request.Headers.Add(TestAuthHandler.PermissionsHeader, GatewayPermissions.PaymentsAdmin);

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe($"/v1/payments/{order}/refunds");
    }

    [Fact]
    public async Task A_refund_without_the_permission_is_refused_at_the_edge()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        int before = stub.ReceivedPaths.Count;

        using HttpRequestMessage request = new(
            HttpMethod.Post,
            $"/api/v1/payments/{Guid.CreateVersion7()}/refunds");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        stub.ReceivedPaths.Count.ShouldBe(before);
    }

    /// <summary>ADR-258: the refund's order is a guid, so no other first segment rides its route.</summary>
    [Fact]
    public async Task A_post_whose_order_is_no_guid_is_not_the_refund_routes_to_forward()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        int before = stub.ReceivedPaths.Count;

        using HttpRequestMessage request = new(HttpMethod.Post, "/api/v1/payments/notifications/refunds");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");
        request.Headers.Add(TestAuthHandler.PermissionsHeader, GatewayPermissions.PaymentsAdmin);

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // The constraint refuses the match, which routing answers as no route at all.
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        stub.ReceivedPaths.Count.ShouldBe(before);
    }

    /// <summary>ADR-241: the notification ingress is not the public edge's, whatever its caller holds.</summary>
    /// <remarks>ADR-258: nor does it ride the refund's route, whose order is a guid.</remarks>
    [Theory]
    [InlineData("/notifications/default", true)]
    [InlineData("/notifications/default", false)]
    [InlineData("/018f4c2e-0000-7000-8000-000000000001/refunds/more", true)]
    [InlineData("/018f4c2e-0000-7000-8000-000000000001/action", true)]
    public async Task No_other_write_under_payments_is_forwarded(string path, bool admin)
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        int before = stub.ReceivedPaths.Count;

        using HttpRequestMessage request = new(HttpMethod.Post, $"/api/v1/payments{path}");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");
        if (admin)
            request.Headers.Add(TestAuthHandler.PermissionsHeader, GatewayPermissions.PaymentsAdmin);

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // No route takes the method, so the answer is the same with the permission as without it.
        response.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
        stub.ReceivedPaths.Count.ShouldBe(before);
    }

    [Fact]
    public async Task The_privacy_route_forwards_the_stripped_path_to_its_cluster()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        Guid request = Guid.CreateVersion7();

        using HttpRequestMessage message = new(HttpMethod.Get, $"/api/v1/privacy/erasure-requests/{request}");
        message.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");
        message.Headers.Add(TestAuthHandler.PermissionsHeader, GatewayPermissions.PrivacyErase);

        HttpResponseMessage response = await client.SendAsync(message, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe($"/v1/privacy/erasure-requests/{request}");
    }

    /// <summary>ADR-374: privacy:erase is staff's, so a customer's own request asks for a signed-in caller.</summary>
    [Fact]
    public async Task The_own_erasure_route_forwards_a_signed_in_caller_and_refuses_an_anonymous_one()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();
        int before = stub.ReceivedPaths.Count;

        HttpResponseMessage anonymous = await client.PostAsync(
            "/api/v1/privacy/erasure-requests/mine",
            content: null,
            TestContext.Current.CancellationToken);

        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        stub.ReceivedPaths.Count.ShouldBe(before);

        using HttpRequestMessage message = new(HttpMethod.Post, "/api/v1/privacy/erasure-requests/mine");
        message.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");
        HttpResponseMessage response = await client.SendAsync(message, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe("/v1/privacy/erasure-requests/mine");
    }

    /// <summary>One path and one method, so nothing else under the group rides the customer's route.</summary>
    [Theory]
    [InlineData("GET", "/mine")]
    [InlineData("POST", "/mine/more")]
    [InlineData("POST", "/018f4c2e-0000-7000-8000-000000000001/reissue")]
    [InlineData("GET", "/018f4c2e-0000-7000-8000-000000000001")]
    public async Task Everything_else_under_privacy_still_asks_for_the_permission(string method, string suffix)
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();
        int before = stub.ReceivedPaths.Count;

        using HttpRequestMessage message = new(
            new HttpMethod(method),
            $"/api/v1/privacy/erasure-requests{suffix}");
        message.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response = await client.SendAsync(message, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        stub.ReceivedPaths.Count.ShouldBe(before);
    }

    [Theory]
    [InlineData("GET", "/status")]
    [InlineData("GET", "/documents")]
    [InlineData("POST", "/full")]
    [InlineData("POST", "/documents/0199e0a0-0000-7000-8000-000000000001/resend")]
    public async Task The_exchange_route_forwards_its_permissions_holder_and_no_other_caller(string method, string path)
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();
        int before = stub.ReceivedPaths.Count;

        using HttpRequestMessage without = new(HttpMethod.Parse(method), $"/api/v1/exchange{path}");
        without.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");
        HttpResponseMessage refused = await client.SendAsync(without, TestContext.Current.CancellationToken);

        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        stub.ReceivedPaths.Count.ShouldBe(before);

        using HttpRequestMessage message = new(HttpMethod.Parse(method), $"/api/v1/exchange{path}");
        message.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");
        message.Headers.Add(TestAuthHandler.PermissionsHeader, GatewayPermissions.ExchangeAdmin);
        HttpResponseMessage response = await client.SendAsync(message, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe($"/v1/exchange{path}");
    }

    /// <summary>ADR-366: a customer's own read, so a signed-in caller needs no permission at the edge.</summary>
    [Fact]
    public async Task The_receipts_route_forwards_a_signed_in_caller_and_refuses_an_anonymous_one()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();
        Guid order = Guid.CreateVersion7();
        int before = stub.ReceivedPaths.Count;

        HttpResponseMessage anonymous = await client.GetAsync(
            $"/api/v1/receipts/{order}",
            TestContext.Current.CancellationToken);

        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        stub.ReceivedPaths.Count.ShouldBe(before);

        using HttpRequestMessage message = new(HttpMethod.Get, $"/api/v1/receipts/{order}");
        message.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");
        HttpResponseMessage response = await client.SendAsync(message, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.Last().ShouldBe($"/v1/receipts/{order}");
    }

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

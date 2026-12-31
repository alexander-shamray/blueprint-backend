// Removed with: Payments
using System.Net;
using Shouldly;
using Xunit;

namespace Gateway.Api.Tests;

/// <summary>Payments's routes (§10.2), driven through the forwarder to a stub.</summary>
public sealed class PaymentsRouteTests(StubDestination stub) : IClassFixture<StubDestination>
{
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
}

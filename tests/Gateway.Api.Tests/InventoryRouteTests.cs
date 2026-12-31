// Removed with: Inventory
using System.Net;
using Shouldly;
using Xunit;

namespace Gateway.Api.Tests;

/// <summary>Inventory's routes (§10.2), driven through the forwarder to a stub.</summary>
public sealed class InventoryRouteTests(StubDestination stub) : IClassFixture<StubDestination>
{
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

    /// <summary>403, not 401, for an authenticated caller without the permission, as §10.5's table draws.</summary>
    [Fact]
    public async Task The_admin_route_refuses_an_authenticated_caller_without_the_permission()
    {
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        using HttpRequestMessage request = new(HttpMethod.Get, "/api/v1/inventory/stock");
        request.Headers.Add(TestAuthHandler.UserHeader, "018f4c2e");

        HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}

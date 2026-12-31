// Removed with: Privacy
using System.Net;
using Shouldly;
using Xunit;

namespace Gateway.Api.Tests;

/// <summary>Privacy's routes (§10.2), driven through the forwarder to a stub.</summary>
public sealed class PrivacyRouteTests(StubDestination stub) : IClassFixture<StubDestination>
{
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
    [InlineData("POST", "")]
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
}

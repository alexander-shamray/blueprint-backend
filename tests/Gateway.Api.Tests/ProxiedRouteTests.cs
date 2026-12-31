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
            await client.GetAsync(ProbeRoute.Public, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // The last path: the stub is a class fixture, and another test sends this same path.
        stub.ReceivedPaths.Last().ShouldBe("/v1/probe/public");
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
}

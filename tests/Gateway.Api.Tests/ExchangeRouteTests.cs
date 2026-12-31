// Removed with: Exchange
using System.Net;
using Shouldly;
using Xunit;

namespace Gateway.Api.Tests;

/// <summary>Exchange's routes (§10.2), driven through the forwarder to a stub.</summary>
public sealed class ExchangeRouteTests(StubDestination stub) : IClassFixture<StubDestination>
{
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
}

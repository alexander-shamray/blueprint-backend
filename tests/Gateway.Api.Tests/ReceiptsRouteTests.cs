// Removed with: Receipts
using System.Net;
using Shouldly;
using Xunit;

namespace Gateway.Api.Tests;

/// <summary>Receipts's routes (§10.2), driven through the forwarder to a stub.</summary>
public sealed class ReceiptsRouteTests(StubDestination stub) : IClassFixture<StubDestination>
{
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
}

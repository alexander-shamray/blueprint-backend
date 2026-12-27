using Common.TestSupport;
using Shouldly;
using Xunit;

namespace Gateway.Api.Tests;

/// <summary>The edge's own request metric over a relayed event stream, whose route is one the ordinary reads
/// share, so no route selector could leave it out of §13.6's latency.</summary>
public sealed class RelayedStreamMetricTests(StubDestination stub) : IClassFixture<StubDestination>
{
    private const string Route = "/api/v1/catalog/products";

    [Fact]
    public async Task A_relayed_event_stream_is_tagged_and_an_ordinary_answer_on_its_route_is_not()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();
        using RecordedRequests requests = new(factory.Services);

        await client.GetStringAsync($"{Route}?{StubDestination.BodySizeQuery}=16", ct);
        IReadOnlyDictionary<string, object?> ordinary = await requests.NextAsync(ct);
        await client.GetStringAsync($"{Route}?{StubDestination.EventStreamQuery}", ct);
        IReadOnlyDictionary<string, object?> stream = await requests.NextAsync(ct);

        stream["http.route"].ShouldBe(ordinary["http.route"]);
        ordinary.ShouldNotContainKey("http.response.streamed");
        stream["http.response.streamed"].ShouldBe("true");
    }
}

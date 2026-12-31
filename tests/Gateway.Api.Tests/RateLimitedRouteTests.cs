using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;
using Xunit;

namespace Gateway.Api.Tests;

/// <summary>§10.3's limiter driven until it rejects, which it never does without <c>UseRateLimiter</c>.</summary>
public sealed class RateLimitedRouteTests(StubDestination stub) : IClassFixture<StubDestination>
{
    /// <summary>The <c>anonymous</c> policy's fixed window (§10.3).</summary>
    private static readonly int PermitLimit = new GatewayRateLimitOptions().AnonymousPermitLimit;

    /// <summary>The <c>authenticated</c> policy's token bucket (§10.3).</summary>
    private static readonly int TokenLimit = new GatewayRateLimitOptions().AuthenticatedTokenLimit;

    private const string PublicRoute = ProbeRoute.Public;

    /// <summary>Authenticated at the edge, and rate-limited per subject (§10.2).</summary>
    private const string AuthenticatedRoute = ProbeRoute.Authenticated;

    /// <summary>The budget and the §10.5 shape on one exhaustion.</summary>
    [Fact]
    public async Task The_anonymous_window_admits_its_budget_and_refuses_the_next_as_problem_json()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();

        for (int i = 0; i < PermitLimit; i++)
        {
            HttpResponseMessage permitted = await client.GetAsync(PublicRoute, ct);

            permitted.StatusCode.ShouldBe(
                HttpStatusCode.NoContent,
                $"request {i + 1} of {PermitLimit} is inside the window");
        }

        HttpResponseMessage rejected = await client.GetAsync(PublicRoute, ct);

        rejected.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        rejected.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("application/problem+json");

        // Present, not rounded: a minute's window leaves tens of seconds, which floor and ceiling both pass.
        rejected.Headers.RetryAfter.ShouldNotBeNull();
        rejected.Headers.RetryAfter!.Delta.ShouldNotBeNull();
        rejected.Headers.RetryAfter.Delta!.Value.ShouldBeGreaterThan(TimeSpan.Zero);

        using JsonDocument body = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync(ct));

        body.RootElement.GetProperty("status").GetInt32().ShouldBe(429);
        body.RootElement.GetProperty("title").GetString().ShouldBe("Too many requests");
        body.RootElement.GetProperty("correlationId").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    /// <summary>A caller that accepts no problem body keeps the 429 and its header (§10.3).</summary>
    [Fact]
    public async Task A_refusal_of_a_caller_that_accepts_only_an_event_stream_is_still_a_429_with_its_retry_after()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        using StubbedGatewayFactory factory = new(stub.Address);
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Accept", "text/event-stream");

        for (int i = 0; i < PermitLimit; i++)
            (await client.GetAsync(PublicRoute, ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        HttpResponseMessage rejected = await client.GetAsync(PublicRoute, ct);

        rejected.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        rejected.Headers.RetryAfter.ShouldNotBeNull();
    }

    /// <remarks>
    /// It stays green with <c>UseRateLimiter</c> above <c>UseAuthentication</c>, so it does not guard §4.2's order.
    /// </remarks>
    [Fact]
    public async Task The_authenticated_policy_gives_each_subject_its_own_bucket()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        // No queue and a token a minute, so subject-a is spent until it is refused, however long that takes, and a
        // shared bucket refuses subject-b next (§10.3).
        using StubbedGatewayFactory stubbed = new(stub.Address);
        using WebApplicationFactory<Program> factory = stubbed.WithWebHostBuilder(builder => builder
            .UseSetting(Budget(nameof(GatewayRateLimitOptions.AuthenticatedQueueLimit)), "0")
            .UseSetting(Budget(nameof(GatewayRateLimitOptions.AuthenticatedTokensPerPeriod)), "1"));
        using HttpClient client = factory.CreateClient();

        int answered = 0;
        HttpStatusCode spent;
        while ((spent = (await Get(client, "subject-a", ct)).StatusCode) == HttpStatusCode.NoContent
               && answered <= 2 * TokenLimit)
            answered++;

        spent.ShouldBe(HttpStatusCode.TooManyRequests, "subject-a is refused once its bucket is spent");
        answered.ShouldBeGreaterThanOrEqualTo(TokenLimit, "subject-a's bucket holds the platform's limit");

        HttpResponseMessage other = await Get(client, "subject-b", ct);

        other.StatusCode.ShouldBe(
            HttpStatusCode.NoContent,
            "subject-b holds its own bucket, where a shared one is spent");
    }

    private static string Budget(string name) => $"{GatewayRateLimitOptions.SectionName}:{name}";

    private static async Task<HttpResponseMessage> Get(HttpClient client, string subject, CancellationToken ct)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, AuthenticatedRoute);
        request.Headers.Add(TestAuthHandler.UserHeader, subject);

        return await client.SendAsync(request, ct);
    }
}

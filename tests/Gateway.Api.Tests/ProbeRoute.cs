namespace Gateway.Api.Tests;

/// <summary>Two routes of the suite's own, so a test of the edge itself outlives every service (ADR-447).</summary>
internal static class ProbeRoute
{
    public const string Cluster = "probe";
    public const string PublicId = "probe-public";

    /// <summary>GET alone, for anybody, under the <c>anonymous</c> limiter.</summary>
    public const string Public = "/api/v1/probe/public";

    /// <summary>Every method, for a signed-in caller, under the <c>authenticated</c> limiter.</summary>
    public const string Authenticated = "/api/v1/probe/private";

    /// <summary>Both, layered over the shipped file as a deployment's own routes are.</summary>
    public static IEnumerable<KeyValuePair<string, string>> Settings(string destination) =>
    [
        new($"ReverseProxy:Clusters:{Cluster}:Destinations:d1:Address", destination),
        new($"ReverseProxy:Routes:{PublicId}:ClusterId", Cluster),
        new($"ReverseProxy:Routes:{PublicId}:Match:Path", Public + "/{**catch-all}"),
        new($"ReverseProxy:Routes:{PublicId}:Match:Methods:0", "GET"),
        new($"ReverseProxy:Routes:{PublicId}:AuthorizationPolicy", "anonymous"),
        new($"ReverseProxy:Routes:{PublicId}:RateLimiterPolicy", GatewayRateLimiterPolicies.Anonymous),
        new($"ReverseProxy:Routes:{PublicId}:Transforms:0:PathRemovePrefix", "/api"),
        new("ReverseProxy:Routes:probe-private:ClusterId", Cluster),
        new("ReverseProxy:Routes:probe-private:Match:Path", Authenticated + "/{**catch-all}"),
        new("ReverseProxy:Routes:probe-private:AuthorizationPolicy", "authenticated"),
        new("ReverseProxy:Routes:probe-private:RateLimiterPolicy", GatewayRateLimiterPolicies.Authenticated),
        new("ReverseProxy:Routes:probe-private:Transforms:0:PathRemovePrefix", "/api")
    ];
}

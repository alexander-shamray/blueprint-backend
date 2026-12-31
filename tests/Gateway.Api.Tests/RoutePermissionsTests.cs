using System.Net;
using Shouldly;
using Xunit;

namespace Gateway.Api.Tests;

/// <summary>A route to a service outside the platform, guarded by a permission configuration names (ADR-269).</summary>
public sealed class RoutePermissionsTests(StubDestination stub) : IClassFixture<StubDestination>
{
    private const string Permission = "partner:read";

    [Fact]
    public async Task A_configured_permission_admits_its_holder_and_refuses_everyone_else()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        using PartnerFactory factory = new(stub.Address, Permission, Permission);
        using HttpClient client = factory.CreateClient();

        (await client.SendAsync(Request(user: null, permission: null), ct))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        HttpResponseMessage forbidden = await client.SendAsync(Request("018f4c2e", permission: null), ct);

        // 403, not 401, for a caller who signed in, and in §10.5's one error shape.
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await GatewayPipelineTests.ShouldBeProblemJson(forbidden);

        (await client.SendAsync(Request("018f4c2e", "partner:write"), ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        stub.ReceivedPaths.ShouldNotContain("/v1/partner/items", "a refused request reaches no destination");

        (await client.SendAsync(Request("018f4c2e", Permission), ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        stub.ReceivedPaths.ShouldContain("/v1/partner/items");
    }

    /// <summary>The section declares a policy; a route's name alone never creates one (§10.2).</summary>
    [Fact]
    public void A_route_naming_a_permission_the_section_does_not_hold_refuses_to_start()
    {
        using PartnerFactory factory = new(stub.Address, "partner:write", Permission);

        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(() => _ = factory.Services);

        thrown.ToString().ShouldContain("partner:write");
    }

    /// <summary>Case-blind, as the policy map is, so no entry replaces a policy a shipped route runs under.</summary>
    [Theory]
    [InlineData("authenticated")]
    [InlineData("Authenticated")]
    [InlineData("PARTNER:read")]
    public void A_configured_name_another_policy_holds_refuses_to_start(string taken)
    {
        using PartnerFactory factory = new(stub.Address, Permission, Permission, taken);

        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(() => _ = factory.Services);

        thrown.ToString().ShouldContain($"'RoutePermissions:1' names '{taken}'");
    }

    /// <summary>YARP answers these itself, so a route naming one would never meet the policy (§10.2).</summary>
    [Theory]
    [InlineData("anonymous")]
    [InlineData("Default")]
    public void A_configured_name_yarp_reserves_refuses_to_start(string reserved)
    {
        using PartnerFactory factory = new(stub.Address, Permission, Permission, reserved);

        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(() => _ = factory.Services);

        thrown.ToString().ShouldContain($"'RoutePermissions:1' names '{reserved}'");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void A_blank_entry_refuses_to_start(string blank)
    {
        using PartnerFactory factory = new(stub.Address, Permission, Permission, blank);

        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(() => _ = factory.Services);

        thrown.ToString().ShouldContain("'RoutePermissions:1' is blank");
    }

    /// <summary>The key as it was written, since binding the list to an array would close the gap.</summary>
    [Fact]
    public void A_refusal_names_the_entry_s_own_key()
    {
        using GappedFactory factory = new(stub.Address);

        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(() => _ = factory.Services);

        thrown.ToString().ShouldContain("'RoutePermissions:7' is blank");
    }

    private static HttpRequestMessage Request(string? user, string? permission)
    {
        HttpRequestMessage request = new(HttpMethod.Get, "/api/v1/partner/items");

        if (user is not null)
            request.Headers.Add(TestAuthHandler.UserHeader, user);

        if (permission is not null)
            request.Headers.Add(TestAuthHandler.PermissionsHeader, permission);

        return request;
    }

    /// <summary>The shipped file, with a route and a cluster of the deployment's own layered over it.</summary>
    private sealed class PartnerFactory(string destination, string routePolicy, params string[] permissions)
        : StubbedGatewayFactory(destination)
    {
        private readonly string _destination = destination;

        protected override IEnumerable<KeyValuePair<string, string>> AdditionalSettings =>
        [
            .. base.AdditionalSettings,
            new("ReverseProxy:Clusters:partner:Destinations:d1:Address", _destination),
            new("ReverseProxy:Routes:partner:ClusterId", "partner"),
            new("ReverseProxy:Routes:partner:Match:Path", "/api/v1/partner/{**catch-all}"),
            new("ReverseProxy:Routes:partner:AuthorizationPolicy", routePolicy),
            new("ReverseProxy:Routes:partner:RateLimiterPolicy", GatewayRateLimiterPolicies.Authenticated),
            new("ReverseProxy:Routes:partner:Transforms:0:PathRemovePrefix", "/api"),
            .. permissions.Select((p, i) => new KeyValuePair<string, string>($"RoutePermissions:{i}", p))
        ];
    }

    private sealed class GappedFactory(string destination) : StubbedGatewayFactory(destination)
    {
        protected override IEnumerable<KeyValuePair<string, string>> AdditionalSettings =>
        [
            .. base.AdditionalSettings,
            new("RoutePermissions:0", Permission),
            new("RoutePermissions:7", " ")
        ];
    }
}

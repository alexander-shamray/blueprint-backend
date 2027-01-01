using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using Common.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>§11.5's and ADR-052's grants against a real Keycloak, as a wrong realm still compiles.</summary>
[Collection(nameof(KeycloakCollection))]
public sealed partial class KeycloakIdentityTests(KeycloakFixture keycloak)
{
    /// <summary>ADR-052's address permission as a literal, since this suite may not reference Ordering.</summary>
    private const string DeliveryAddress = "orders:delivery-address";

    private static readonly JwtSecurityTokenHandler Tokens = new();

    private static async Task<HttpStatusCode> StatusOfAsync(HttpClient client, string path, string token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using HttpResponseMessage response = await client.SendAsync(
            request,
            TestContext.Current.CancellationToken);

        return response.StatusCode;
    }

    /// <summary>A client made here, as every shipped one goes with its host (ADR-447).</summary>
    [Fact]
    public async Task A_service_validating_the_realm_accepts_a_client_that_holds_the_scope()
    {
        string token = await ScopedTokenAsync("scoped-client");

        // Scope and audience are different claims, joined only by the realm's audience mapper (§11.5).
        Tokens.ReadJwtToken(token).Audiences.ShouldContain(AuthenticationExtensions.Audience);

        await using WebApplication service = await ServiceValidatingTheRealm();
        using HttpClient client = service.GetTestClient();

        // The real registration, discovery document, keys and audience, which §12.4's fixture cannot reach.
        (await StatusOfAsync(client, "/protected", token)).ShouldBe(HttpStatusCode.OK);

        // It shares a worker's issuer, key and audience, so its 403 can only be the permission (ADR-052).
        (await StatusOfAsync(client, "/address", token)).ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_client_without_the_scope_is_refused_by_that_service()
    {
        const string Unrelated = "unrelated-client";
        const string Secret = "unrelated-secret";

        await keycloak.CreateClientAsync(Unrelated, Secret);

        (bool granted, string token) = await keycloak.ClientCredentialsAsync(Unrelated, Secret);

        // Same realm, issuer and signing key; only the audience is missing.
        granted.ShouldBeTrue();
        Tokens.ReadJwtToken(token).Audiences.ShouldNotContain(AuthenticationExtensions.Audience);

        await using WebApplication service = await ServiceValidatingTheRealm();
        using HttpClient client = service.GetTestClient();

        (await StatusOfAsync(client, "/protected", token)).ShouldBe(HttpStatusCode.Unauthorized);
    }

    /// <summary>A token of a client with the platform's scope and no permission.</summary>
    private async Task<string> ScopedTokenAsync(string clientId)
    {
        const string Secret = "scoped-secret";

        await keycloak.CreateClientAsync(clientId, Secret, AuthenticationExtensions.Audience);
        (bool granted, string token) = await keycloak.ClientCredentialsAsync(clientId, Secret);
        granted.ShouldBeTrue();

        return token;
    }

    /// <summary>A minimal host running the platform's own token validation rather than Catalog (§11.5).</summary>
    private async Task<WebApplication> ServiceValidatingTheRealm()
    {
        // Development, as the container speaks plain HTTP and §11.3 allows that only there.
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });

        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Configuration[AuthenticationExtensions.AuthorityKey] = keycloak.Authority;

        // The platform's own registration, so this proves what a service validates.
        builder.AddJwtAuthentication();

        // RequirePermission, so this policy and Ordering's agree on the claim type (§11.4).
        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy(DeliveryAddress, p => p.RequirePermission(DeliveryAddress));

        WebApplication app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/protected", () => Results.Ok()).RequireAuthorization();
        app.MapGet("/address", () => Results.Ok()).RequireAuthorization(DeliveryAddress);

        await app.StartAsync(TestContext.Current.CancellationToken);

        return app;
    }
}

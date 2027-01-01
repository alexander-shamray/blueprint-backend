// Removed with the last of: Catalog, Exchange, Inventory, Shipping
using System.IdentityModel.Tokens.Jwt;
using Common.Web;
using Shouldly;
using Xunit;

namespace Web.Bff.Tests;

/// <content>Each calling host's own client, as the shipped realm holds it.</content>
public sealed partial class KeycloakIdentityTests
{
    // A row each, which tools/remove-service takes out with the client; the BFF's holds no permission.
    [Theory]
    [InlineData("web-bff", "local-dev-secret", "")]
    [InlineData("shipping-worker", "local-dev-shipping-secret", "orders:delivery-address")]
    [InlineData("exchange-api", "local-dev-exchange-secret", "catalog:import inventory:import")]
    public async Task A_calling_hosts_client_is_issued_exactly_the_grant_its_record_names(
        string client,
        string secret,
        string grant)
    {
        (bool granted, string token) = await keycloak.ClientCredentialsAsync(client, secret);

        granted.ShouldBeTrue(
            $"the realm must hold {client} with service accounts enabled (§11.5, ADR-052, ADR-368)");

        JwtSecurityToken jwt = Tokens.ReadJwtToken(token);

        // Without the audience, the permission rides a token no service validates.
        jwt.Audiences.ShouldContain(AuthenticationExtensions.Audience);

        // Exactly, as ADR-052 sizes this credential by what a thief could read with it. §11.4's vocabulary is a
        // person's; a host holds a permission only where its read crosses subjects.
        string[] permissions =
        [
            .. jwt.Claims.Where(c => c.Type == PermissionClaim.Type).Select(c => c.Value)
        ];

        permissions.ShouldBe(grant.Split(' ', StringSplitOptions.RemoveEmptyEntries), ignoreOrder: true);
    }
}

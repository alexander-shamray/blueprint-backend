// Removed with: Ordering
using System.Net;
using Common.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Shouldly;
using Xunit;

namespace Web.Bff.Tests;

/// <content>A reader outside the platform (ADR-344), over-granted a permission of the orders it reads.</content>
public sealed partial class KeycloakIdentityTests
{
    /// <summary>ADR-344's client as the shipped script makes it, its account then given a role it was never owed.
    /// </summary>
    [Fact]
    public async Task An_outside_address_reader_is_issued_the_address_grant_and_no_role_added_to_its_account()
    {
        const string Reader = "routing-worker";

        string secret = await keycloak.CreateAddressReaderAsync(Reader);
        await keycloak.OverGrantAsync(Reader, "orders:list");
        (bool granted, string token) = await keycloak.ClientCredentialsAsync(Reader, secret);

        granted.ShouldBeTrue("the script prints the secret of the client it created");
        Tokens
            .ReadJwtToken(token)
            .Claims.Where(c => c.Type == PermissionClaim.Type)
            .Select(c => c.Value)
            .ShouldBe([DeliveryAddress]);

        await using WebApplication service = await ServiceValidatingTheRealm();
        using HttpClient client = service.GetTestClient();

        (await StatusOfAsync(client, "/address", token)).ShouldBe(HttpStatusCode.OK);
    }
}

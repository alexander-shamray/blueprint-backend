// Removed with: Shipping
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Shouldly;
using Xunit;

namespace Web.Bff.Tests;

/// <content>ADR-052's address reader, against a service that asks for its permission.</content>
public sealed partial class KeycloakIdentityTests
{
    [Fact]
    public async Task The_address_reader_is_issued_exactly_its_grant_and_the_BFF_is_refused_with_its_own()
    {
        string worker = await IssuedExactlyAsync("shipping-worker", "local-dev-shipping-secret", DeliveryAddress);
        (_, string bff) = await keycloak.ClientCredentialsAsync(BffClient, BffSecret);

        await using WebApplication service = await ServiceValidatingTheRealm();
        using HttpClient client = service.GetTestClient();

        (await StatusOfAsync(client, "/address", worker)).ShouldBe(HttpStatusCode.OK);

        // The BFF shares issuer, key and audience, so its 403 can only be the permission (ADR-052).
        (await StatusOfAsync(client, "/address", bff)).ShouldBe(HttpStatusCode.Forbidden);
    }
}

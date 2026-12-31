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
    public async Task A_service_requiring_the_permission_accepts_the_worker_and_refuses_the_BFF()
    {
        (_, string worker) = await keycloak.ClientCredentialsAsync("shipping-worker", "local-dev-shipping-secret");
        (_, string bff) = await keycloak.ClientCredentialsAsync(BffClient, BffSecret);

        await using WebApplication service = await ServiceValidatingTheRealm();
        using HttpClient client = service.GetTestClient();

        (await StatusOfAsync(client, "/address", worker)).ShouldBe(HttpStatusCode.OK);

        // The BFF shares issuer, key and audience, so its 403 can only be the permission (ADR-052).
        (await StatusOfAsync(client, "/address", bff)).ShouldBe(HttpStatusCode.Forbidden);
    }
}

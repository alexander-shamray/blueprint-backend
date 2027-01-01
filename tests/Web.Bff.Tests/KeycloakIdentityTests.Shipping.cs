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
    public async Task A_service_requiring_the_permission_accepts_the_worker()
    {
        (_, string worker) = await keycloak.ClientCredentialsAsync("shipping-worker", "local-dev-shipping-secret");

        await using WebApplication service = await ServiceValidatingTheRealm();
        using HttpClient client = service.GetTestClient();

        (await StatusOfAsync(client, "/address", worker)).ShouldBe(HttpStatusCode.OK);
    }
}

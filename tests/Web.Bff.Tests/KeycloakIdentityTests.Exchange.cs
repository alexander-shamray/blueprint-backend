// Removed with: Exchange
using Xunit;

namespace Web.Bff.Tests;

/// <content>ADR-368's importer, whose host does not refuse a wider token.</content>
public sealed partial class KeycloakIdentityTests
{
    [Fact]
    public async Task The_importer_is_issued_exactly_its_grant() =>
        await IssuedExactlyAsync("exchange-api", "local-dev-exchange-secret", "catalog:import", "inventory:import");
}

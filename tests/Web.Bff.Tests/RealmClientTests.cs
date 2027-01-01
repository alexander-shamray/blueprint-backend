using System.Text.Json;
using Shouldly;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>The clients the realm gives a grant of their own (§11.5).</summary>
public partial class RealmClientTests
{
    private static readonly JsonDocument Realm = JsonDocument.Parse(
        File.ReadAllText(RepositoryFile.Locate(RepositoryFile.RealmExport)));

    [Fact]
    public void The_service_account_clients_are_exactly_the_credentialed_hosts()
    {
        string[] serviceAccounts =
        [
            .. Realm.RootElement
                .GetProperty("clients")
                .EnumerateArray()
                .Where(c =>
                    c.TryGetProperty("serviceAccountsEnabled", out JsonElement enabled) &&
                    enabled.GetBoolean())
                .Select(c => c.GetProperty("clientId").GetString()!)
        ];

        // Each secret holder is a synchronous coupling (§11.5), so an undecided client fails. A line each, which
        // tools/remove-service takes out with the client.
        // The BFF's own; ADR-052's readers of an address and of a contact; ADR-368's importer.
        serviceAccounts.ShouldBe(
            [
                "web-bff",
                "shipping-worker",
                "notifications-worker",
                "exchange-api"
            ],
            ignoreOrder: true);
    }
}

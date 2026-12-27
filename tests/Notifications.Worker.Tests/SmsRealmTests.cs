using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Notifications.Worker.Tests;

/// <summary>The shipped realm's user profile keeps a customer from editing the number, its flag or its date.</summary>
/// <remarks>ADR-270: Keycloak never clears the verified flag, so an edited number would keep the old one's.</remarks>
public sealed class SmsRealmTests
{
    [Theory]
    [InlineData("phoneNumber")]
    [InlineData("phoneNumberVerified")]
    [InlineData("phoneNumberVerifiedUntil")]
    public void Only_an_administrator_edits_the_attribute(string name)
    {
        JsonNode attribute = Profile()["attributes"]!
            .AsArray()
            .Where(a => (string?)a!["name"] == name)
            .ShouldHaveSingleItem()!;

        attribute["permissions"]!["edit"]!.AsArray().Select(role => (string?)role).ShouldBe(["admin"]);
    }

    [Fact]
    public void An_attribute_the_profile_does_not_declare_is_nobody_s_to_write() =>
        Profile()["unmanagedAttributePolicy"].ShouldBeNull();

    private static JsonNode Profile()
    {
        string path = Path.Combine(
            RepositoryRoot.Locate(),
            "deploy",
            "compose",
            "keycloak",
            "realm-export.json");
        JsonNode realm = JsonNode.Parse(File.ReadAllText(path))!;
        JsonNode component = realm["components"]!["org.keycloak.userprofile.UserProfileProvider"]!
            .AsArray()
            .ShouldHaveSingleItem()!;

        return JsonNode.Parse((string)component["config"]!["kc.user.profile.config"]![0]!)!;
    }
}

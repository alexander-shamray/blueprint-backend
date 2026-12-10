using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace Keycloak.PhoneSignIn.Tests;

/// <summary>The provider options the fixture hands Keycloak are Compose's, read with no container.</summary>
public sealed partial class ComposeOptionsTests
{
    private const string Prefix = "KC_SPI_AUTHENTICATOR__PHONE_SIGN_IN__";

    [Fact]
    public void Compose_names_the_simulator_beside_keycloak_with_a_key_and_a_calling_code_nobody_holds()
    {
        string root = PhoneSignInFixture.RepositoryRoot();
        Dictionary<string, string> options =
            PhoneSignInFixture.ComposeOptions(root).ToDictionary(option => option.Name, option => option.Value);

        options[Prefix + "SMS_BASE_URL"].ShouldBe("http://sms-simulator/");
        options[Prefix + "SMS_API_KEY"].ShouldNotBeNullOrWhiteSpace("ADR-302 refuses a base address without a key");
        options[Prefix + "COUNTRY_CODES"].ShouldBe("999", "the simulator's scripted numbers, which E.164 gives nobody");

        string infrastructure = File.ReadAllText(Path.Combine(root, "deploy", "compose", "infrastructure.yml"));
        Service().IsMatch(infrastructure).ShouldBeTrue(
            "Keycloak starts from infrastructure.yml, so the simulator it sends through is in that file too");
    }

    [GeneratedRegex(@"^  sms-simulator:\r?$", RegexOptions.Multiline)]
    private static partial Regex Service();
}

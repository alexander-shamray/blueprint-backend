using System.Text.Json.Nodes;
using System.Xml;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Shipping.Conformance.Tests.Protocol;
using Shouldly;
using Xunit;

namespace Shipping.Conformance.Tests.Suite;

/// <summary>What the suite is given: a profile or a setting it cannot run on fails, and never excuses.</summary>
public sealed class SuiteInputTests
{
    private static string SimulatorProfile => File.ReadAllText(ConformanceSettings.SimulatorProfile);

    [Fact]
    public void The_simulators_profile_excuses_the_three_rules_its_mappings_cannot_keep_and_no_scenario()
    {
        // A fourth excuse here is a rule the suite stops asking of the simulator in CI, so it is a reviewed edit.
        Profile profile = Profile.Load(ConformanceSettings.SimulatorProfile);

        profile.Excused.Keys.ShouldBe(Profile.Rules, ignoreOrder: true);
        Profile.Scenarios.ShouldAllBe(scenario => profile.Address(scenario) != null);
    }

    [Theory]
    [InlineData("\"booked\": {", "\"booking\": {")]
    [InlineData("\"excused\": {", "\"excuses\": {")]
    [InlineData("\"refusesKey\":", "\"refuseKey\":")]
    [InlineData("\"The simulator checks no key.\"", "\" \"")]
    [InlineData("\"The simulator checks no key.\"", "null")]
    [InlineData("\"city\": \"Almaty\", ", "")]
    [InlineData("\"country\": \"KZ\"", "\"country\": null")]
    [InlineData("\"line2\":", "\"line3\":")]
    [InlineData("\"scenarios\": {", "\"unknownReference\": \" \", \"scenarios\": {")]
    public void A_profile_whole_but_for_one_edit_is_refused(string sound, string broken)
    {
        // From the simulator's profile, which parses: the one edit is all that is wrong with each.
        SimulatorProfile.ShouldContain(sound);
        Profile.Parse(SimulatorProfile);

        Should.Throw<ConformanceException>(() =>
            Profile.Parse(SimulatorProfile.Replace(sound, broken, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{ "scenarios": [] }""")]
    [InlineData("""{ "scenarios": null }""")]
    [InlineData("""{ "scenarios": {} }""")]
    public void A_profile_that_names_no_scenarios_is_refused(string json) =>
        Should.Throw<ConformanceException>(() => Profile.Parse(json));

    [Fact]
    public void A_scenario_is_given_an_address_or_excused_and_not_both()
    {
        JsonNode profile = JsonNode.Parse(SimulatorProfile)!;
        profile["scenarios"]!["tooLate"]!["excused"] = "The sandbox collects nothing.";
        Should.Throw<ConformanceException>(() => Profile.Parse(profile.ToJsonString()));

        profile["scenarios"]!["tooLate"]!.AsObject().Remove("address");
        Profile parsed = Profile.Parse(profile.ToJsonString());

        parsed.Address(Profile.TooLate).ShouldBeNull();
        parsed.Excused[Profile.TooLate].ShouldBe("The sandbox collects nothing.");
    }

    [Fact]
    public void With_no_address_the_suite_is_the_simulators_and_brings_its_local_defaults()
    {
        ConformanceSettings settings = ConformanceSettings.Read(_ => null);

        settings.BaseAddress.ShouldBeNull();
        settings.ProfilePath.ShouldBe(ConformanceSettings.SimulatorProfile);
        settings.ApiKey.ShouldNotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(ConformanceSettings.ApiKeyKey)]
    [InlineData(ConformanceSettings.ProfileKey)]
    public void A_carrier_at_an_address_names_its_key_and_its_profile(string missing)
    {
        Dictionary<string, string> given = new()
        {
            [ConformanceSettings.BaseAddressKey] = "https://connector.invalid/carrier",
            [ConformanceSettings.ApiKeyKey] = ReferenceCarrier.ApiKey,
            [ConformanceSettings.ProfileKey] = "/profile.json"
        };
        ConformanceSettings.Read(given.GetValueOrDefault)
            .BaseAddress.ShouldBe(new Uri("https://connector.invalid/carrier/"));
        given.Remove(missing);

        Should.Throw<ConformanceException>(() => ConformanceSettings.Read(given.GetValueOrDefault))
            .Message.ShouldContain(missing);
    }

    [Theory]
    [InlineData(ConformanceSettings.BaseAddressKey, "ftp://connector.invalid")]
    [InlineData(ConformanceSettings.BaseAddressKey, "connector")]
    [InlineData(ConformanceSettings.WaitKey, "0")]
    [InlineData(ConformanceSettings.WaitKey, "3601")]
    [InlineData(ConformanceSettings.WaitKey, "soon")]
    public void A_setting_it_cannot_run_on_is_refused(string key, string value) =>
        Should.Throw<ConformanceException>(() => ConformanceSettings.Read(name => name == key ? value : null))
            .Message.ShouldContain(key);

    [Fact]
    public async Task The_suites_figures_are_the_documents()
    {
        OpenApiReaderSettings settings = new();
        settings.AddYamlReader();
        await using FileStream stream =
            File.OpenRead(Path.Combine(CarrierFixture.Repository(), "docs", "protocols", "carrier-v1.yaml"));
        ReadResult read =
            await OpenApiDocument.LoadAsync(stream, "yaml", settings, TestContext.Current.CancellationToken);
        IDictionary<string, IOpenApiSchema> schemas = read.Document!.Components!.Schemas!;
        JsonNode caller = ((JsonNodeExtension)read.Document.Extensions!["x-caller"]).Node;

        schemas["Reference"].MaxLength.ShouldBe(Figures.MaxReferenceLength);
        schemas["Booking"].Properties!["trackingNumber"].MaxLength.ShouldBe(Figures.MaxTrackingNumberLength);
        schemas["Booking"].Properties!["trackingNumber"].Pattern.ShouldBe(Figures.TrackingNumberPattern);
        schemas["Refusal"].Properties!["code"].MaxLength.ShouldBe(Figures.MaxCodeLength);
        schemas["Event"].Properties!["id"].MaxLength.ShouldBe(Figures.MaxEventIdLength);
        schemas["Events"].Properties!["events"].MaxItems.ShouldBe(Figures.MaxEvents);
        caller["maxAnswerBytes"]!.GetValue<decimal>().ShouldBe(Figures.MaxAnswerBytes);
        XmlConvert.ToTimeSpan(caller["requestTimeout"]!.GetValue<string>()).ShouldBe(Figures.RequestTimeout);
        XmlConvert.ToTimeSpan(caller["clockSkew"]!.GetValue<string>()).ShouldBe(Figures.ClockSkew);
    }
}

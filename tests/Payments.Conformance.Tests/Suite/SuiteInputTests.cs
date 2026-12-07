using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Payments.Conformance.Tests.Suite;

/// <summary>What the suite is given: a profile or a setting it cannot run on fails, and never excuses.</summary>
public sealed class SuiteInputTests
{
    [Fact]
    public void The_simulators_profile_excuses_the_three_rules_its_mappings_cannot_keep_and_no_scenario()
    {
        // A fourth excuse here is a rule the suite stops asking of the simulator in CI, so it is a reviewed edit.
        Profile profile = Profile.Load(ConformanceSettings.SimulatorProfile);

        profile.Excused.Keys.ShouldBe(
            [Profile.KeyReuse, Profile.ReadFollowsWrites, Profile.FindByKey],
            ignoreOrder: true);
        Profile.Scenarios.ShouldAllBe(scenario => profile.Amount(scenario) != null);
    }

    [Theory]
    [InlineData("""{ "currency": "eur", "scenarios": {} }""")]
    [InlineData("""{ "currency": "EUR", "scenarios": { "authorised": { "amountMinor": 4210 } } }""")]
    [InlineData("""{ "currency": "EUR", "scenarios": { "authorized": { "amountMinor": 4210 } } }""")]
    [InlineData("""{ "currency": "EUR", "scenarios": { "authorised": 4210 } }""")]
    [InlineData("""{ "currency": "EUR", "excused": { "keyReuse": " " } }""")]
    [InlineData("""{ "currency": "EUR", "excused": { "keyReused": "It keeps no key." } }""")]
    [InlineData("""{ "currency": "EUR", "excused": { "authorised": "A scenario is excused where it is named." } }""")]
    public void A_profile_that_misnames_or_leaves_out_a_scenario_or_an_excuse_is_refused(string json) =>
        Should.Throw<ConformanceException>(() => Profile.Parse(json));

    [Theory]
    [InlineData("\"currency\": \"EUR\"", "\"currency\": 978")]
    [InlineData("\"unknownReference\": \"psp_unknown\"", "\"unknownReference\": 7")]
    [InlineData("\"unknownReference\"", "\"unknownRefrence\"")]
    [InlineData("\"excused\": {", "\"excuses\": {")]
    [InlineData("\"currency\": \"EUR\",", "\"currency\": \"EUR\", \"other\": {},")]
    public void A_profile_whole_but_for_one_member_misnamed_or_mistyped_is_refused(string sound, string broken)
    {
        // From the simulator's profile, which parses: the one edit is all that is wrong with each.
        string json = File.ReadAllText(ConformanceSettings.SimulatorProfile);
        json.ShouldContain(sound);
        Profile.Parse(json);

        Should.Throw<ConformanceException>(() => Profile.Parse(json.Replace(sound, broken, StringComparison.Ordinal)));
    }

    [Fact]
    public void A_profile_whose_scenarios_is_no_object_is_refused_for_that()
    {
        JsonNode profile = JsonNode.Parse(File.ReadAllText(ConformanceSettings.SimulatorProfile))!;
        profile["scenarios"] = new JsonArray();

        Should.Throw<ConformanceException>(() => Profile.Parse(profile.ToJsonString()))
            .Message.ShouldContain("scenarios is an object");
    }

    [Fact]
    public void A_profile_whose_excused_is_no_object_is_refused()
    {
        JsonNode profile = JsonNode.Parse(File.ReadAllText(ConformanceSettings.SimulatorProfile))!;
        profile["excused"] = "none";

        Should.Throw<ConformanceException>(() => Profile.Parse(profile.ToJsonString()))
            .Message.ShouldContain("excused");
    }

    [Fact]
    public void A_scenario_excused_with_a_reason_has_no_amount()
    {
        string scenarios = string.Join(
            ",",
            Profile.Scenarios.Select(name => $"\"{name}\": {{ \"excused\": \"The sandbox has no such course.\" }}"));

        Profile profile = Profile.Parse($"{{ \"currency\": \"EUR\", \"scenarios\": {{ {scenarios} }} }}");

        profile.Amount(Profile.Captured).ShouldBeNull();
        profile.Excused[Profile.Captured].ShouldBe("The sandbox has no such course.");
    }

    [Fact]
    public void With_no_address_the_suite_is_the_simulators_and_brings_its_local_defaults()
    {
        ConformanceSettings settings = ConformanceSettings.Read(_ => null);

        settings.BaseAddress.ShouldBeNull();
        settings.Driver.ShouldBe(ConformanceSettings.SimulatorDriver);
        settings.ProfilePath.ShouldBe(ConformanceSettings.SimulatorProfile);
        settings.Secret.ShouldBe("local-dev-notification-secret");
    }

    [Theory]
    [InlineData(ConformanceSettings.ApiKeyKey)]
    [InlineData(ConformanceSettings.SecretKey)]
    [InlineData(ConformanceSettings.ProfileKey)]
    public void A_channel_of_anyone_elses_names_its_key_its_secret_and_its_profile(string missing)
    {
        Dictionary<string, string> given = new()
        {
            [ConformanceSettings.BaseAddressKey] = "https://connector.invalid",
            [ConformanceSettings.ApiKeyKey] = "not-a-real-key",
            [ConformanceSettings.SecretKey] = "not-a-real-secret",
            [ConformanceSettings.ProfileKey] = "/profile.json"
        };
        given.Remove(missing);

        Should.Throw<ConformanceException>(() => ConformanceSettings.Read(given.GetValueOrDefault))
            .Message.ShouldContain(missing);
    }

    [Theory]
    [InlineData(ConformanceSettings.BaseAddressKey, "ftp://connector.invalid")]
    [InlineData(ConformanceSettings.DriverKey, "console")]
    [InlineData(ConformanceSettings.DriverKey, ConformanceSettings.NoDriver)]
    [InlineData(ConformanceSettings.WaitKey, "0")]
    public void A_setting_it_cannot_run_on_is_refused(string key, string value) =>
        Should.Throw<ConformanceException>(() => ConformanceSettings.Read(name => name == key ? value : null));

    [Fact]
    public void A_simulator_at_an_address_is_driven_with_the_local_defaults()
    {
        Dictionary<string, string> given = new()
        {
            [ConformanceSettings.BaseAddressKey] = "http://psp-simulator",
            [ConformanceSettings.DriverKey] = ConformanceSettings.SimulatorDriver
        };

        ConformanceSettings settings = ConformanceSettings.Read(given.GetValueOrDefault);

        settings.BaseAddress.ShouldBe(new Uri("http://psp-simulator/"));
        settings.ProfilePath.ShouldBe(ConformanceSettings.SimulatorProfile);
    }
}

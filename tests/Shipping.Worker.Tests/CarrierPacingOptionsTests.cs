using Common.Infrastructure.Validation;
using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Shipping.Infrastructure.Carrier;
using Shouldly;
using Xunit;

namespace Shipping.Worker.Tests;

/// <summary>The carrier loops' pace: production's by default, and only a lease a pass outlives refused.</summary>
public sealed class CarrierPacingOptionsTests
{
    private static ValidateOptionsResult Validate(CarrierPacingOptions options) =>
        new AnnotatedOptionsValidator<CarrierPacingOptions>().Validate(null, options);

    [Fact]
    public void An_unset_section_runs_the_loops_at_the_pace_ADR_063_sizes()
    {
        // Literals, not the workers' constants: a default that moved with its constant would pass by construction.
        CarrierPacingOptions pace = new();

        pace.FulfilmentClaimBatchSize.ShouldBe(1);
        pace.FulfilmentLeaseSeconds.ShouldBe(60);
        pace.FulfilmentTick.ShouldBe(TimeSpan.FromSeconds(5));
        pace.TrackingClaimBatchSize.ShouldBe(20);
        pace.TrackingLeaseSeconds.ShouldBe(45);
        pace.TrackingTick.ShouldBe(TimeSpan.FromSeconds(5));
        pace.TrackingPollInterval.ShouldBe(TimeSpan.FromSeconds(30));

        Validate(pace).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void A_fulfilment_batch_its_lease_cannot_cover_in_turn_is_refused()
    {
        // Two rows of 42.5 seconds each, booked one after the other, outrun the default minute.
        ValidateOptionsResult refused = Validate(new CarrierPacingOptions { FulfilmentClaimBatchSize = 2 });

        refused.Failed.ShouldBeTrue();
        refused.FailureMessage.ShouldNotBeNull().ShouldContain(nameof(CarrierPacingOptions.FulfilmentLeaseSeconds));

        Validate(new CarrierPacingOptions { FulfilmentClaimBatchSize = 2, FulfilmentLeaseSeconds = 90 })
            .Succeeded.ShouldBeTrue("a lease grown with the batch covers both turns");
    }

    [Fact]
    public void A_tracking_batch_needs_no_longer_lease_since_its_rows_are_polled_at_once()
    {
        Validate(new CarrierPacingOptions { TrackingClaimBatchSize = CarrierPacingOptions.MaximumClaimBatchSize })
            .Succeeded.ShouldBeTrue();

        Validate(new CarrierPacingOptions { TrackingLeaseSeconds = 19 })
            .FailureMessage.ShouldNotBeNull().ShouldContain(nameof(CarrierPacingOptions.TrackingLeaseSeconds));
    }

    [Fact]
    public void A_pace_the_loops_cannot_keep_is_refused()
    {
        Validate(new CarrierPacingOptions { FulfilmentClaimBatchSize = 0 }).Failed.ShouldBeTrue();
        Validate(new CarrierPacingOptions { TrackingTick = TimeSpan.Zero }).Failed.ShouldBeTrue();
        Validate(new CarrierPacingOptions { TrackingPollInterval = TimeSpan.FromMilliseconds(500) })
            .FailureMessage.ShouldNotBeNull().ShouldContain(nameof(CarrierPacingOptions.TrackingPollInterval));
        Validate(new CarrierPacingOptions { TrackingTick = TimeSpan.FromSeconds(30) })
            .FailureMessage.ShouldNotBeNull().ShouldContain(nameof(CarrierPacingOptions.TrackingTick));
    }

    [Fact]
    public void The_stress_override_unpaces_both_loops_with_a_pace_the_validator_admits()
    {
        // Read from the override, strictly: a misspelt key would otherwise leave its default and still pass.
        IConfigurationSection section = StressOverride.Configuration().GetSection(CarrierPacingOptions.SectionName);
        CarrierPacingOptions stress = section.Get<CarrierPacingOptions>(Strict).ShouldNotBeNull();

        Validate(stress).Succeeded.ShouldBeTrue();

        CarrierPacingOptions production = new();
        (stress.FulfilmentClaimBatchSize / stress.FulfilmentTick.TotalSeconds).ShouldBeGreaterThan(
            production.FulfilmentClaimBatchSize / production.FulfilmentTick.TotalSeconds,
            "the override exists to take the carrier's booking rate out of the run");
        stress.TrackingPollInterval.ShouldBeLessThan(production.TrackingPollInterval);
    }

    [Fact]
    public void A_key_the_options_do_not_hold_fails_the_strict_read_of_the_override()
    {
        IConfigurationSection section = StressOverride
            .Configuration(["      CarrierPacing__TrackingClaimBatchSise: \"200\""])
            .GetSection(CarrierPacingOptions.SectionName);

        Should.Throw<InvalidOperationException>(() => section.Get<CarrierPacingOptions>(Strict))
            .Message.ShouldContain("TrackingClaimBatchSise");
    }

    [Fact]
    public void A_key_the_override_cannot_read_is_refused_rather_than_dropped()
    {
        string[] unread =
        [
            "CarrierPacing_TrackingTick",
            "CarrierPacing__",
            "Carrier-Pacing__TrackingTick",
            "TrackingTick",
            "CarrierPacing:TrackingTick",
        ];

        foreach (string key in unread)
        {
            Should.Throw<InvalidOperationException>(() => StressOverride.Configuration([$"      {key}: \"00:00:01\""]))
                .Message.ShouldContain(key);
        }

        // Single quotes, and a bare value holding a space, still put the key before the judge.
        string[] spelledOtherwise =
        [
            "      'CarrierPacing_TrackingTick': '00:00:01'",
            "      CarrierPacing_TrackingTick: 00:00:01 extra",
            "      - CarrierPacing_TrackingTick=a b",
            "      - 'CarrierPacing_TrackingTick=00:00:01'",
            "      CarrierPacing_TrackingTick: it's",
            "      - CarrierPacing_TrackingTick=it's",
            "      'CarrierPacing_TrackingTick': 'it''s'",
            "      - \"CarrierPacing_TrackingTick=a #b\"",
            "      - \"CarrierPacing_TrackingTick=a\\\"b\"",
            "      CarrierPacing_TrackingTick: \"a\\\"b\"",
        ];

        foreach (string line in spelledOtherwise)
        {
            Should.Throw<InvalidOperationException>(() => StressOverride.Configuration([line]))
                .Message.ShouldContain("CarrierPacing_TrackingTick");
        }

        // A well-formed key whose double-quoted value holds an escape YAML would unescape is refused, not kept raw.
        string[] escaped =
        [
            "      CarrierPacing__TrackingTick: \"a\\\"b\"",
            "      - \"CarrierPacing__TrackingTick=a\\\\b\"",
            "      CarrierPacing__TrackingTick: \"00:00:01\\n\"",
        ];

        foreach (string line in escaped)
        {
            Should.Throw<InvalidOperationException>(() => StressOverride.Configuration([line]))
                .Message.ShouldContain("CarrierPacing__TrackingTick");
        }

        IConfiguration read = StressOverride.Configuration([
            "      carrierPacing__TrackingTik: \"00:00:01\"",
            "      'CarrierPacing__TrackingTick': '00:00:04'",
            "      - 'CarrierPacing__TrackingClaimBatchSize=200'",
            "      COMPlus_gcServer: \"1\"",
            "      - CarrierPacing__HashInValue=a#b",
            "      - CarrierPacing__QuoteAtEnd=abc'",
            "      CarrierPacing__Spaced: two words # and a comment",
            "      CarrierPacing__Escaped: 'it''s'",
            "      - 'CarrierPacing__EscapedItem=it''s'",
            "      - \"CarrierPacing__QuotedHash=a #b\"",
            "      \"CarrierPacing__Tracking2Tick\" : \"00:00:02\"",
            "      - CarrierPacing__FulfilmentTick=00:00:03",
            "      CarrierPacing__BareSlash: a\\b",
            "      - \"CarrierPacing__FulfilmentLeaseSeconds=60\"",
            "      DOTNET_gcServer: \"1\"",
            "      Kestrel__Endpoints__0__Url: \"\"",
            "  Seq:",
        ]);

        read["CarrierPacing:TrackingTik"].ShouldBe("00:00:01");
        read["CarrierPacing:Tracking2Tick"].ShouldBe("00:00:02");
        read["CarrierPacing:FulfilmentTick"].ShouldBe("00:00:03");
        read["CarrierPacing:BareSlash"].ShouldBe("a\\b");
        read["Kestrel:Endpoints:0:Url"].ShouldBe(string.Empty);
        read["CarrierPacing:FulfilmentLeaseSeconds"].ShouldBe("60");
        read["DOTNET_gcServer"].ShouldBeNull();
        read["CarrierPacing:TrackingTick"].ShouldBe("00:00:04");
        read["CarrierPacing:TrackingClaimBatchSize"].ShouldBe("200");
        read["COMPlus_gcServer"].ShouldBeNull();
        read["CarrierPacing:HashInValue"].ShouldBe("a#b");
        read["CarrierPacing:QuoteAtEnd"].ShouldBe("abc'");
        read["CarrierPacing:Spaced"].ShouldBe("two words");
        read["CarrierPacing:Escaped"].ShouldBe("it's");
        read["CarrierPacing:EscapedItem"].ShouldBe("it's");
        read["CarrierPacing:QuotedHash"].ShouldBe("a #b");
    }

    private static void Strict(BinderOptions binder) => binder.ErrorOnUnknownConfiguration = true;
}

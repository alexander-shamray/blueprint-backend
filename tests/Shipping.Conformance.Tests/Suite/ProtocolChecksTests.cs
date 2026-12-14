using System.Reflection;
using Shouldly;
using Xunit;

namespace Shipping.Conformance.Tests.Suite;

/// <summary>
/// The suite's own suite (ADR-275): every check passes a carrier that serves the whole protocol with nothing
/// excused, and each way of breaking the protocol fails the check that is there to see it.
/// </summary>
public sealed class ProtocolChecksTests
{
    private const string Replayed = "a booking replayed under its key answers the same booking";
    private const string OwnReference = "two shipments to one address are booked under two references";
    private const string UnnamedMember = "a booking with a member the document does not name is booked";
    private const string Refused = "a refused booking answers 422 with a code, and the same when replayed";
    private const string Cancelled = "a cancellation answers cancelled, and the same when replayed";
    private const string UnknownReference = "a reference never given has no events";
    private const string Booked = "a booking answers booked with a reference and a tracking number, and can be read";
    private const string TooLate =
        "a cancellation of a parcel the carrier has answers too late, and the same when replayed";
    private const string Delivered = "a parcel's events reach delivered, and each stays listed as it was";
    private const string RefusesKey = "a booking without the carrier's key is refused, and is made once sent with it";

    private const string Strict =
        $$"""
        {
          "scenarios": {
            "booked": { "address": { "line1": "1", "city": "A", "postalCode": "1", "country": "KZ" } },
            "refused": {
              "address": { "line1": "1", "city": "A", "country": "KZ", "postalCode": "{{ReferenceCarrier.RefusedCode}}"}
            },
            "delivered": {
              "address": { "line1": "1", "city": "A", "postalCode": "{{ReferenceCarrier.MovingCode}}", "country": "KZ" }
            },
            "tooLate": {
              "address": { "line1": "1", "city": "A", "postalCode": "{{ReferenceCarrier.MovingCode}}", "country": "KZ" }
            }
          }
        }
        """;

    public static TheoryData<string> Checks => [.. ProtocolChecks.All.Select(check => check.Name)];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Checks))]
    public async Task A_carrier_that_serves_the_protocol_passes(string check)
    {
        List<string> said = [];

        await RunAsync(Flaw.None, check, said);

        said.ShouldBeEmpty("a strict profile excuses nothing, so a check that says so ran nothing");
    }

    [Theory]
    [InlineData(Flaw.TrackingNumberLinks, Booked, "the tracking number")]
    [InlineData(Flaw.ReferenceIsTooLong, Booked, "the reference")]
    [InlineData(Flaw.AnswerIsTooLarge, Booked, "got no answer")]
    [InlineData(Flaw.RedirectsTheBooking, Booked, "answered 307")]
    [InlineData(Flaw.ReplayBooksAnother, Replayed, "replayed under its key")]
    [InlineData(Flaw.OneReferenceForAll, OwnReference, "both booked as")]
    [InlineData(Flaw.RefusesAnUnnamedMember, UnnamedMember, "answered 400")]
    [InlineData(Flaw.RefusalHasNoCode, Refused, "the code")]
    [InlineData(Flaw.BookingMemberIsNoText, Booked, "a code that is neither")]
    [InlineData(Flaw.BookingMemberIsNoText, Refused, "a reference that is neither")]
    [InlineData(Flaw.CancellationCodeIsNoText, Cancelled, "A cancellation answered a code")]
    [InlineData(Flaw.CancellationCodeIsNoText, TooLate, "collected parcel answered a code")]
    [InlineData(Flaw.TakesAnyKey, RefusesKey, "neither 401 nor 403")]
    [InlineData(Flaw.RemembersARefusedKey, RefusesKey, "sent again with it")]
    [InlineData(Flaw.AnswersAReplayToAnyKey, RefusesKey, "repeated with no key")]
    [InlineData(Flaw.CancelsOnce, Cancelled, "A cancellation replayed")]
    [InlineData(Flaw.CancelsACollectedParcel, TooLate, "of a collected parcel")]
    [InlineData(Flaw.NeverDelivers, Delivered, "no event with status delivered")]
    [InlineData(Flaw.ListsTheNewestEventAlone, Delivered, "as the one before it did")]
    [InlineData(Flaw.NewIdsAtEachRead, Delivered, "as the one before it did")]
    [InlineData(Flaw.OneIdForAll, Delivered, "two events under one id")]
    [InlineData(Flaw.EventHasNoOffset, Delivered, "with its offset")]
    [InlineData(Flaw.EventIsAhead, Delivered, "ahead of this clock")]
    [InlineData(Flaw.AnyReferenceHasEvents, UnknownReference, "never gave")]
    public async Task A_carrier_that_breaks_a_rule_fails_the_check_for_it(Flaw flaw, string check, string why) =>
        (await Should.ThrowAsync<ConformanceException>(() => RunAsync(flaw, check, []))).Message.ShouldContain(why);

    [Fact]
    public void Every_flaw_and_every_check_has_a_case()
    {
        // A flaw in no case above is a rule nothing is seen to enforce, and a check in none is never seen to fail.
        (Flaw Flaw, string Check)[] cases = [.. typeof(ProtocolChecksTests)
            .GetMethod(nameof(A_carrier_that_breaks_a_rule_fails_the_check_for_it))!
            .GetCustomAttributesData()
            .Where(attribute => attribute.AttributeType == typeof(InlineDataAttribute))
            .Select(attribute =>
                (IReadOnlyList<CustomAttributeTypedArgument>)attribute.ConstructorArguments[0].Value!)
            .Select(data => ((Flaw)data[0].Value!, (string)data[1].Value!))];

        Enum.GetValues<Flaw>().Except([Flaw.None]).ShouldBeSubsetOf(cases.Select(c => c.Flaw));
        ProtocolChecks.All.Select(check => check.Name).ShouldBeSubsetOf(cases.Select(c => c.Check));
    }

    [Theory]
    [InlineData(Profile.OwnReference, Flaw.OneReferenceForAll, OwnReference)]
    [InlineData(Profile.UnknownReferenceRule, Flaw.AnyReferenceHasEvents, UnknownReference)]
    [InlineData(Profile.RefusesKey, Flaw.TakesAnyKey, RefusesKey)]
    public async Task An_excused_rule_passes_and_says_why(string rule, Flaw flaw, string check)
    {
        string excusing = Strict.Replace(
            "\"scenarios\"",
            $"\"excused\": {{ \"{rule}\": \"It cannot.\" }}, \"scenarios\"",
            StringComparison.Ordinal);
        List<string> said = [];

        await RunAsync(flaw, check, said, excusing);

        said.ShouldBe([$"excused, {rule}: It cannot."]);
    }

    private static async Task RunAsync(Flaw flaw, string check, List<string> said, string profile = Strict)
    {
        await using ReferenceCarrier carrier = await ReferenceCarrier.StartAsync(flaw);
        using HttpClient toCarrier = CarrierClient.Http(carrier.Address);
        toCarrier.Timeout = Timeout.InfiniteTimeSpan; // No flaw is a late answer, and the carrier is in process.

        Target target = new(
            new CarrierClient(toCarrier, ReferenceCarrier.ApiKey),
            Profile.Parse(profile),
            TimeSpan.FromSeconds(flaw == Flaw.NeverDelivers ? 1 : 60),
            TimeSpan.FromMilliseconds(10),
            said.Add);

        await ProtocolChecks.All.Single(c => c.Name == check).RunAsync(target, Ct);
    }
}

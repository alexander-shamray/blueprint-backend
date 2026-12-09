using System.Reflection;
using Shouldly;
using Xunit;

namespace Notifications.Conformance.Tests.Suite;

/// <summary>
/// The suite's own suite (ADR-270, ADR-259): every check passes a provider that serves the whole protocol with
/// nothing excused, and each way of breaking the protocol fails the check that is there to see it.
/// </summary>
public sealed class ProtocolChecksTests
{
    private const string Accepted =
        "a message to a number in service answers 202 accepted, whatever script its text is in";
    private const string Refused = "a message to a number the provider will never send to answers 422 refused";
    private const string RefusesKey =
        "a message without the provider's key is refused, and is accepted once sent with it";
    private const string AcceptedRepeated = "a repeat of an accepted message is answered accepted, whatever its body";
    private const string RefusedRepeated = "a repeat of a refused message is answered refused, whatever its body";

    private const string ReadAccepted = "a read of an accepted message answers 200 with a status, or 404 or 405";
    private const string ReadUnknown = "a read of an id never sent answers 404, or 405";
    private const string ReadRefusesKey = "a read without the provider's key is refused";

    private const string Strict =
        $$"""
        {
          "scenarios": {
            "accepted": { "number": "+447700900123" },
            "refused": { "number": "{{ReferenceProvider.RefusedNumber}}" }
          }
        }
        """;

    public static TheoryData<string> Checks => [.. ProtocolChecks.All.Select(check => check.Name)];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Checks))]
    public async Task A_provider_that_serves_the_protocol_passes(string check)
    {
        List<string> said = [];

        await RunAsync(Flaw.None, check, said);

        said.ShouldBeEmpty("a strict profile excuses nothing, so a check that says so ran nothing");
    }

    [Theory]
    [InlineData(Flaw.AcceptsWith200, Accepted, "answered 200")]
    [InlineData(Flaw.AcceptedStatusIsNotAccepted, Accepted, "status 'queued'")]
    [InlineData(Flaw.RefusesNonLatinText, Accepted, "answered 400")]
    [InlineData(Flaw.RedirectsTheMessage, Accepted, "answered 307")]
    [InlineData(Flaw.SendsToAnyNumber, Refused, "answered 202")]
    [InlineData(Flaw.RefusalHasNoStatus, Refused, "with status ''")]
    [InlineData(Flaw.TakesAnyKey, RefusesKey, "neither 401 nor 403")]
    [InlineData(Flaw.RemembersARefusedKey, RefusesKey, "sent again with it")]
    [InlineData(Flaw.AnswersAReplayToAnyKey, RefusesKey, "repeated with no key")]
    [InlineData(Flaw.ForgetsAcceptedIds, AcceptedRepeated, "repeated with another body")]
    [InlineData(Flaw.ForgetsRefusedIds, RefusedRepeated, "repeated with another body")]
    [InlineData(Flaw.ReadHasNoStatus, ReadAccepted, "with status ''")]
    [InlineData(Flaw.ReadAnswers204, ReadAccepted, "answered 204")]
    [InlineData(Flaw.ReadsAnUnknownIdAsDelivered, ReadUnknown, "answered 200, not 404")]
    [InlineData(Flaw.TakesAnyKey, ReadRefusesKey, "neither 401 nor 403")]
    public async Task A_provider_that_breaks_a_rule_fails_the_check_for_it(Flaw flaw, string check, string why) =>
        (await Should.ThrowAsync<ConformanceException>(() => RunAsync(flaw, check, []))).Message.ShouldContain(why);

    [Fact]
    public void Every_flaw_and_every_check_has_a_case()
    {
        // A flaw in no case above is a rule nothing is seen to enforce, and a check in none is never seen to fail.
        (Flaw Flaw, string Check)[] cases = [.. typeof(ProtocolChecksTests)
            .GetMethod(nameof(A_provider_that_breaks_a_rule_fails_the_check_for_it))!
            .GetCustomAttributesData()
            .Where(attribute => attribute.AttributeType == typeof(InlineDataAttribute))
            .Select(attribute =>
                (IReadOnlyList<CustomAttributeTypedArgument>)attribute.ConstructorArguments[0].Value!)
            .Select(data => ((Flaw)data[0].Value!, (string)data[1].Value!))];

        Enum.GetValues<Flaw>().Except([Flaw.None]).ShouldBeSubsetOf(cases.Select(c => c.Flaw));
        ProtocolChecks.All.Select(check => check.Name).ShouldBeSubsetOf(cases.Select(c => c.Check));
    }

    [Theory]
    [InlineData(Profile.RefusesKey, Flaw.TakesAnyKey, RefusesKey)]
    [InlineData(Profile.RemembersId, Flaw.ForgetsAcceptedIds, AcceptedRepeated)]
    [InlineData(Profile.RemembersId, Flaw.ForgetsRefusedIds, RefusedRepeated)]
    [InlineData(Profile.KnowsItsMessages, Flaw.ReadsAnUnknownIdAsDelivered, ReadUnknown)]
    [InlineData(Profile.RefusesKey, Flaw.TakesAnyKey, ReadRefusesKey)]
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
        await using ReferenceProvider provider = await ReferenceProvider.StartAsync(flaw);
        using HttpClient toProvider = ProviderClient.Http(provider.Address);

        Target target = new(new ProviderClient(toProvider, ReferenceProvider.ApiKey), Profile.Parse(profile), said.Add);

        await ProtocolChecks.All.Single(c => c.Name == check).RunAsync(target, Ct);
    }
}

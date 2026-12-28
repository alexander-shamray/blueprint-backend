using Shouldly;
using Xunit;

namespace Payments.Conformance.Tests.Suite;

/// <summary>
/// The suite's own suite (ADR-259): every check passes a provider that serves the whole protocol with nothing
/// excused, and each way of breaking the protocol fails the check that is there to see it.
/// </summary>
public sealed class ProtocolChecksTests
{
    private const string Channel = "reference";
    private const string Secret = "not-a-real-secret";

    // The simulator's amounts, which the reference provider scripts alike, and no excuse.
    private const string Strict =
        """
        {
          "currency": "EUR",
          "scenarios": {
            "authorised": { "amountMinor": 4210 },
            "declined": { "amountMinor": 4201 },
            "captured": { "amountMinor": 4206 },
            "actionApproved": { "amountMinor": 4203 },
            "actionDeclined": { "amountMinor": 4303 },
            "actionUnanswered": { "amountMinor": 4204 },
            "refundSucceeded": { "amountMinor": 4208 },
            "refundFailed": { "amountMinor": 4308 }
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
    [InlineData(Flaw.ReplayOpensAnother, "a start replayed under its key answers the same payment")]
    [InlineData(Flaw.KeyReuseTaken, "a key reused with other figures is refused with 409")]
    [InlineData(Flaw.ErasedPayerRefused, "a start replayed for a payer erased since answers the same payment")]
    [InlineData(
        Flaw.RedirectsInClear,
        "a start that needs its payer names an action, reads pending and can be voided")]
    [InlineData(Flaw.ReadForgetsWrites, "a read follows what was opened, captured, refunded and voided")]
    [InlineData(Flaw.DeclineHasNoCode, "a declined start answers 402 with a code, and the same when replayed")]
    [InlineData(Flaw.UnknownReferenceReads, "a read of a reference never given answers 404")]
    [InlineData(Flaw.KeyFindsNothing, "a start is found under its key")]
    [InlineData(
        Flaw.SignsWithAnotherSecret,
        "an approval is notified signed with the payment's money, and the read agrees")]
    [InlineData(Flaw.StampsLate, "a decline is notified signed, and the read agrees")]
    [InlineData(
        Flaw.NotifiesAnotherAmount,
        "an approval is notified signed with the payment's money, and the read agrees")]
    [InlineData(Flaw.NewEventOnRedelivery, "a notification refused with 409 is sent again as the same event")]
    [InlineData(Flaw.NewEventOnRedelivery, "a notification left unanswered is sent again as the same event")]
    [InlineData(Flaw.NeverSendsAgain, "a notification refused with 409 is sent again as the same event")]
    [InlineData(Flaw.NeverSendsAgain, "a notification left unanswered is sent again as the same event")]
    [InlineData(
        Flaw.RefundNotifiedUnnamed,
        "an accepted refund that succeeds is notified with its id, and the read lists it")]
    [InlineData(
        Flaw.RefundNotifiedUnnamed,
        "an accepted refund that fails is notified with its id, and the read lists it")]
    [InlineData(
        Flaw.StatesNoHoldYetApprovesAHold,
        "an approval is notified signed with the payment's money, and the read agrees")]
    public async Task A_provider_that_breaks_a_rule_fails_the_check_for_it(Flaw flaw, string check) =>
        await Should.ThrowAsync<ConformanceException>(() => RunAsync(flaw, check, []));

    [Theory]
    [InlineData("an approval is notified signed with the payment's money, and the read agrees")]
    [InlineData("a notification refused with 409 is sent again as the same event")]
    [InlineData("a notification left unanswered is sent again as the same event")]
    public async Task A_one_step_channel_passes_with_its_approval_notified_captured(string check)
    {
        List<string> said = [];

        await RunAsync(Flaw.None, check, said, holds: false);

        said.ShouldBeEmpty("a strict profile excuses nothing, so a check that says so ran nothing");
    }

    [Fact]
    public void Every_flaw_is_held_to_a_check()
    {
        // A flaw added to the provider and to no case above would be a rule nothing is seen to enforce.
        IEnumerable<Flaw> held = typeof(ProtocolChecksTests)
            .GetMethod(nameof(A_provider_that_breaks_a_rule_fails_the_check_for_it))!
            .GetCustomAttributesData()
            .Where(attribute => attribute.AttributeType == typeof(InlineDataAttribute))
            .Select(attribute => (Flaw)((IReadOnlyList<System.Reflection.CustomAttributeTypedArgument>)attribute
                .ConstructorArguments[0].Value!)[0].Value!);

        Enum.GetValues<Flaw>().Except([Flaw.None]).ShouldBeSubsetOf(held);
    }

    [Fact]
    public async Task An_excused_check_passes_and_says_why()
    {
        string excusing = Strict.Replace(
            "\"scenarios\"",
            "\"excused\": { \"keyReuse\": \"It keeps no key.\" }, \"scenarios\"",
            StringComparison.Ordinal);
        List<string> said = [];

        await RunAsync(Flaw.KeyReuseTaken, "a key reused with other figures is refused with 409", said, excusing);

        said.ShouldBe(["excused, keyReuse: It keeps no key."]);
    }

    [Theory]
    [InlineData(
        "refusedRedelivery",
        "a notification refused with 409 is sent again as the same event",
        "a notification left unanswered is sent again as the same event")]
    [InlineData(
        "unansweredRedelivery",
        "a notification left unanswered is sent again as the same event",
        "a notification refused with 409 is sent again as the same event")]
    public async Task Each_redelivery_check_is_excused_by_itself(string rule, string excused, string held)
    {
        string excusing = Strict.Replace(
            "\"scenarios\"",
            $"\"excused\": {{ \"{rule}\": \"It sends again later.\" }}, \"scenarios\"",
            StringComparison.Ordinal);
        List<string> said = [];

        await RunAsync(Flaw.NeverSendsAgain, excused, said, excusing);

        said.ShouldBe([$"excused, {rule}: It sends again later."]);
        await Should.ThrowAsync<ConformanceException>(() => RunAsync(Flaw.NeverSendsAgain, held, [], excusing));
    }

    private static async Task RunAsync(
        Flaw flaw,
        string check,
        List<string> said,
        string profile = Strict,
        bool holds = true)
    {
        await using ReferenceProvider provider = await ReferenceProvider.StartAsync(flaw, holds);
        await using NotificationListener listener =
            await NotificationListener.StartAsync("http://127.0.0.1:0", Channel, Secret);
        using HttpClient toProvider = new() { BaseAddress = provider.Address };
        using HttpClient toListener = new() { BaseAddress = listener.Address };
        provider.CallsBack = (toListener, Channel, Secret);

        Target target = new(
            new ChannelClient(toProvider, "not-a-real-key", "EUR"),
            listener,
            provider,
            Profile.Parse(profile),
            TimeSpan.FromSeconds(flaw == Flaw.None ? 10 : 1),
            said.Add);

        await ProtocolChecks.All.Single(c => c.Name == check).RunAsync(target, Ct);
    }
}

using System.Reflection;
using Common.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§9.5's rule over this host: each command it consumes is delivered again unrecorded by a test.</summary>
public class RedeliveryCaseRuleTests(ConsumerCallRuleTests.ComposedFactory factory)
    : IClassFixture<ConsumerCallRuleTests.ComposedFactory>
{
    private static readonly Assembly Host = typeof(Program).Assembly;

    [Fact]
    public void Every_command_this_host_consumes_has_an_unrecorded_redelivery_case()
    {
        RedeliveryCaseRule.Offenders(
                RedeliveryCaseRule.Commands(factory.Composition, Host),
                RedeliveryCaseRule.Cases(typeof(RedeliveryCaseRuleTests).Assembly))
            .ShouldBeEmpty();
    }

    [Fact]
    public void The_rule_above_is_looking_at_this_hosts_commands()
    {
        IReadOnlyList<Type> commands = RedeliveryCaseRule.Commands(factory.Composition, Host);

        // Named, so a command this host gains is seen here before its case is missed above.
        Names(commands).ShouldBe(
            [
                "AmendOrder",
                "CancelOrder",
                "CancelUnfilledOrder",
                "CheckHeldPrices",
                "ConfirmOrder",
                "ExpirePriceWait",
                "FlagOrderForReview",
                "MarkOrderPacked",
                "MarkOrderShipped",
                "RepriceOrder"
            ]);

        // And the rule can fail: with no cases, every command is an offender.
        RedeliveryCaseRule.Offenders(commands, []).Count.ShouldBe(commands.Count);
    }

    private static string[] Names(IEnumerable<Type> types) => [.. types.Select(type => type.Name)];
}

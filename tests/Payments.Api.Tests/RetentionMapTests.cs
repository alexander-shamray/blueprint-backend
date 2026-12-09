using System.Reflection;
using Common.TestSupport;
using Payments.Infrastructure.Reconciliation;
using Payments.Infrastructure.Retention;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>docs/personal-data.md names every retention window this host's types hold (§11.7).</summary>
public class RetentionMapTests
{
    private static readonly Type[] Declared =
    [
        .. RetentionMapRule.BuildingBlocks,
        typeof(NotificationLogOptions),
        typeof(PaymentsRetentionService),
        typeof(ReconciliationOptions)
    ];

    private const string Pace = "the reconciliation's pacing, which keeps nothing (ADR-252)";

    private static readonly Assembly Host = typeof(RetentionMapTests).Assembly;

    private static readonly string[] Prefixes = ["Payments.", "Common."];

    private static readonly NotRetention[] Excluded =
    [
        .. RetentionMapRule.BuildingBlocksNotRetention,
        new(typeof(PaymentsRetentionService), nameof(PaymentsRetentionService.Interval), "the purge's pacing"),
        new(
            typeof(NotificationLogOptions),
            nameof(NotificationLogOptions.MinimumRetention),
            "the floor a stated window is held to, not a window"),
        new(typeof(ReconciliationOptions), nameof(ReconciliationOptions.PendingAge), Pace),
        new(typeof(ReconciliationOptions), nameof(ReconciliationOptions.Tick), Pace),
        new(typeof(ReconciliationOptions), nameof(ReconciliationOptions.Interval), Pace),
        new(typeof(ReconciliationOptions), nameof(ReconciliationOptions.MaxInterval), Pace),
        new(
            typeof(ReconciliationOptions),
            nameof(ReconciliationOptions.CancelledGrace),
            "how long a cancelled payment is asked about, after which its row is unchanged"),
        new(
            typeof(ReconciliationOptions),
            nameof(ReconciliationOptions.RefundOverdueAge),
            "the age an accepted refund is counted at, which keeps nothing (ADR-260)"),
        new(
            typeof(ReconciliationOptions),
            nameof(ReconciliationOptions.CollectionOverdueAge),
            "the age a payment due on delivery is counted at, which keeps nothing (ADR-281)")
    ];

    [Fact]
    public void Every_retention_window_this_host_holds_is_named_in_the_map()
    {
        RetentionMapRule.Offenders(Declared, Excluded).ShouldBeEmpty();
    }

    [Fact]
    public void The_rule_above_is_looking_at_this_hosts_windows()
    {
        // The floor: an offender list is as green over a declared set that holds nothing, a map never read, or a
        // prefix naming no assembly this host reaches.
        RetentionMapRule.Members(Declared).ShouldNotBeEmpty();
        RetentionMapRule.Offenders(Declared, Excluded, map: string.Empty).ShouldNotBeEmpty();
        RetentionMapRule.Undeclared(Host, [], Prefixes).ShouldNotBeEmpty();
        RetentionMapRule.Unreached(Host, Prefixes).ShouldBeEmpty();
    }

    [Fact]
    public void Every_type_this_host_holds_that_bears_a_window_by_name_is_declared()
    {
        RetentionMapRule.Undeclared(Host, Declared, Prefixes).ShouldBeEmpty();
    }
}

using System.Reflection;
using Common.TestSupport;
using Exchange.Infrastructure.Import;
using Shouldly;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>docs/personal-data.md names every retention window this host's types hold (§11.7).</summary>
public class RetentionMapTests
{
    private static readonly Type[] Declared = [.. RetentionMapRule.BuildingBlocks, typeof(ImportOptions)];

    private static readonly Assembly Host = typeof(RetentionMapTests).Assembly;

    private static readonly string[] Prefixes = ["Exchange.", "Common."];

    private static readonly NotRetention[] Excluded =
    [
        .. RetentionMapRule.BuildingBlocksNotRetention,
        new(typeof(ImportOptions), nameof(ImportOptions.ProductsInterval), "how often products are read"),
        new(typeof(ImportOptions), nameof(ImportOptions.PricesInterval), "how often prices are read"),
        new(typeof(ImportOptions), nameof(ImportOptions.StockInterval), "how often a location's figures are read"),
        new(typeof(ImportOptions), nameof(ImportOptions.FullAfterOutage), "the outage everything is read again after")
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

    [Fact]
    public void A_window_a_base_type_declares_is_read_on_the_derived_type()
    {
        RetentionMapRule.Members([typeof(DerivedWindows)]).ShouldBe(["DerivedWindows.Kept", "DerivedWindows.Shared"]);
    }

    private class BaseWindows
    {
        public static readonly TimeSpan Shared = TimeSpan.FromDays(1);

        public TimeSpan Kept { get; init; }
    }

    private sealed class DerivedWindows : BaseWindows;
}

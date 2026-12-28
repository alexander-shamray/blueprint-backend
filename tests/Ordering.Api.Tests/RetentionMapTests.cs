using System.Reflection;
using Common.TestSupport;
using Ordering.Application.Carts.Sharing;
using Ordering.Application.Orders;
using Ordering.Application.RegularPurchases;
using Ordering.Infrastructure.Carts;
using Ordering.Infrastructure.PriceHold;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>docs/personal-data.md names every retention window this host's types hold (§11.7).</summary>
public class RetentionMapTests
{
    private static readonly Type[] Declared =
    [
        .. RetentionMapRule.BuildingBlocks,
        typeof(OrderFulfilmentOptions),
        typeof(OrderAmendmentOptions),
        typeof(CartOptions),
        typeof(SharedCartOptions),
        typeof(RegularPurchaseOptions),
        typeof(PriceHoldOptions),
        typeof(PriceHoldRuleOptions)
    ];

    private static readonly Assembly Host = typeof(RetentionMapTests).Assembly;

    private static readonly string[] Prefixes = ["Ordering.", "Common."];

    private const string Hold = "how long an unpaid order's prices hold; it is kept with its order and names nobody";

    private static readonly NotRetention[] Excluded =
    [
        .. RetentionMapRule.BuildingBlocksNotRetention,
        new(
            typeof(OrderFulfilmentOptions),
            nameof(OrderFulfilmentOptions.ClaimTimeout),
            "how long a claim holds an order; the packer's id leaves the row when it is packed, cancelled or released"),
        new(
            typeof(OrderAmendmentOptions),
            nameof(OrderAmendmentOptions.ConsentTimeout),
            "how long a customer has to answer a proposal or pay for it; it is kept with its order and names nobody"),
        new(
            typeof(RegularPurchaseOptions),
            nameof(RegularPurchaseOptions.RunningOutAhead),
            "how long before the estimate a product is called running out; nothing is deleted on it"),
        new(typeof(PriceHoldOptions), nameof(PriceHoldOptions.DefaultWindow), Hold),
        new(typeof(PriceHoldOptions), nameof(PriceHoldOptions.ConsentTimeout), Hold),
        new(typeof(PriceHoldOptions), nameof(PriceHoldOptions.OverallLimit), Hold),
        new(typeof(PriceHoldRuleOptions), nameof(PriceHoldRuleOptions.Window), Hold)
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

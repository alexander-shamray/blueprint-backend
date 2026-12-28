using Ordering.Domain.Orders;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>When each wait of an unpaid order ends, and when too little is left to begin one.</summary>
public class PriceHoldTimesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Fifteen = TimeSpan.FromMinutes(15);

    /// <param name="left">Seconds from now to the order's limit.</param>
    /// <param name="ends">Seconds from now to the end of the wait, or null where the order is out of time.</param>
    [Theory]
    [InlineData(901, 900)]
    [InlineData(899, 899)]
    [InlineData(60, 60)]
    [InlineData(59, null)]
    [InlineData(-1, null)]
    public void An_extension_ends_at_the_window_or_the_limit_and_is_a_minute_at_least(int left, int? ends) =>
        PriceHoldTimes.Extension(Now, Fifteen, After(left)).ShouldBe(After(ends));

    [Theory]
    [InlineData(1201, 600)]
    [InlineData(1199, 599)]
    [InlineData(660, 60)]
    [InlineData(659, null)]
    [InlineData(-1, null)]
    public void A_proposal_leaves_time_to_pay_before_the_limit_and_a_minute_to_answer(int left, int? ends) =>
        PriceHoldTimes.Proposal(Now, TimeSpan.FromMinutes(10), After(left)).ShouldBe(After(ends));

    [Theory]
    [InlineData(901, 900)]
    [InlineData(899, 899)]
    [InlineData(600, 600)]
    [InlineData(599, null)]
    [InlineData(-1, null)]
    public void A_new_window_ends_at_the_window_or_the_limit_and_is_the_minimum_at_least(int left, int? ends) =>
        PriceHoldTimes.NewWindow(Now, Fifteen, After(left)).ShouldBe(After(ends));

    private static DateTimeOffset After(int seconds) => Now.AddSeconds(seconds);

    private static DateTimeOffset? After(int? seconds) => seconds is { } s ? After(s) : null;
}

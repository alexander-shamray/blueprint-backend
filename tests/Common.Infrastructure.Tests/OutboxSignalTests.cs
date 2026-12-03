using Common.Infrastructure.Outbox;
using Shouldly;
using Xunit;

namespace Common.Infrastructure.Tests;

/// <summary>The dispatcher's wake holds one request, whatever raised it and how often (ADR-228).</summary>
public class OutboxSignalTests
{
    [Fact]
    public void A_signal_nothing_has_raised_is_pending()
    {
        new OutboxSignal().Raised.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public void A_raise_completes_the_request()
    {
        OutboxSignal signal = new();

        signal.Raise();

        signal.Raised.IsCompleted.ShouldBeTrue();
    }

    [Fact]
    public void Raises_before_a_take_are_one_request()
    {
        OutboxSignal signal = new();

        signal.Raise();
        signal.Raise();
        signal.Raise();
        signal.Take();

        // One take answers all three: a second request standing here would start a pass with no commit behind it.
        signal.Raised.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public void A_raise_after_a_take_is_a_new_request()
    {
        OutboxSignal signal = new();
        signal.Raise();
        signal.Take();

        signal.Raise();

        signal.Raised.IsCompleted.ShouldBeTrue();
    }

    [Fact]
    public void A_take_with_nothing_raised_leaves_a_waiter_its_request()
    {
        OutboxSignal signal = new();
        Task waited = signal.Raised;

        signal.Take();
        signal.Raise();

        // The task a loop already holds still completes, or a raise between its read and its wait would be lost.
        waited.IsCompleted.ShouldBeTrue();
    }
}

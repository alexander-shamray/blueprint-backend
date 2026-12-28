using Ordering.Application.Orders.GetSagaState;
using Ordering.Infrastructure.Messaging;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>What §9.6's saga says it waits for, by the state and the flags its row holds (ADR-277).</summary>
[Collection(nameof(OrderFulfilmentSagaCollection))]
public class OrderFulfilmentProcessTests
{
    [Fact]
    public void Every_state_the_machine_rests_in_names_what_it_waits_for()
    {
        // The names are strings on this side of §4.2, so the machine's own list is what holds them.
        OrderFulfilmentSaga saga = new();
        string[] resting = [.. saga.States.Select(s => s.Name).Where(n => n is not ("Initial" or "Final"))];

        resting.ShouldNotBeEmpty("the machine declared no states, so nothing below was checked");

        foreach (string state in resting)
            Waits(state).ShouldNotBeEmpty($"{state} is owed something, and an operator is told nothing");
    }

    [Theory]
    [InlineData("AwaitingStock", "stock_reservation")]
    [InlineData("EndingPayment", "payment_end")]
    [InlineData("AwaitingPrice", "new_price")]
    [InlineData("AwaitingConfirmation", "order_confirmation")]
    [InlineData("Confirmed", "despatch")]
    public void A_state_with_one_wait_names_it(string state, string expected) =>
        Waits(state).ShouldBe([expected]);

    [Fact]
    public void A_withheld_step_waits_for_the_cancellation_and_not_for_the_answer_it_will_not_act_on()
    {
        Waits("AwaitingStock", cancelled: true).ShouldBe(["order_cancellation"]);

        // The verdict is still owed until it lands; an authorisation then clears it and the state stays (§9.6).
        Waits("AwaitingPayment", verdict: true, cancelled: true)
            .ShouldBe(["payment_verdict", "order_cancellation"]);
        Waits("AwaitingPayment", verdict: false, cancelled: true).ShouldBe(["order_cancellation"]);
        Waits("AwaitingPayment", verdict: true).ShouldBe(["payment_verdict"]);
        Waits("EndingPayment", verdict: true, cancelled: true).ShouldBe(["payment_end", "order_cancellation"]);
        Waits("EndingPayment", verdict: false, cancelled: true).ShouldBe(["order_cancellation"]);
        Waits("AwaitingPrice", cancelled: true).ShouldBe(["order_cancellation"]);
    }

    [Fact]
    public void A_price_being_compared_is_a_wait_beside_the_payments()
    {
        Waits("AwaitingPayment", verdict: true, comparing: true).ShouldBe(["payment_verdict", "price_check"]);

        // The flag outlives the state, and only this state asked.
        Waits("AwaitingConfirmation", comparing: true).ShouldBe(["order_confirmation"]);
        Waits("Compensating", verdict: true, released: true, comparing: true).ShouldBe(["payment_verdict"]);
    }

    [Theory]
    [InlineData(false, false, new[] { "stock_release" })]
    [InlineData(true, false, new[] { "stock_release", "payment_verdict" })]
    [InlineData(true, true, new[] { "payment_verdict" })]
    public void Compensating_names_the_halves_that_have_not_settled(bool verdict, bool released, string[] expected) =>
        Waits("Compensating", verdict, released).ShouldBe(expected);

    [Fact]
    public void A_state_a_newer_release_wrote_is_answered_rather_than_failed() =>
        Waits("NotOfThisRelease").ShouldBeEmpty();

    private static IReadOnlyList<string> Waits(
        string state,
        bool verdict = false,
        bool released = false,
        bool cancelled = false,
        bool comparing = false) =>
        OrderFulfilmentProcess.WaitsFor(state, verdict, released, cancelled, comparing);
}

using Common.Contracts.Inventory.V1;
using Common.Contracts.Inventory.V2;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Infrastructure.Messaging;
using Shouldly;
using Xunit;
using static Ordering.Application.Tests.OrderFulfilmentSagaHarness;

namespace Ordering.Application.Tests;

/// <summary>§9.6's wait for a payment on an order whose price is held to a time.</summary>
/// <remarks>The clock is fixed, so a delay reads as what is left to the instant it was armed for (§9.6).</remarks>
[Collection(nameof(OrderFulfilmentSagaCollection))]
public class OrderFulfilmentSagaPriceHoldTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Deadline = Start.AddMinutes(30);

    private static readonly DateTimeOffset Limit = Start.AddMinutes(60);

    /// <summary>The package turns a delay into a time and back, on the machine's clock.</summary>
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task The_payment_wait_is_armed_for_the_orders_own_deadline()
    {
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: new SteppedClock(Start));
        await using (provider)
        {
            Guid orderId = await AwaitPaymentAsync(harness);

            Timer timer = Timers(harness, orderId).ShouldHaveSingleItem();
            timer.ArmedFor.ShouldBe(Deadline);
            timer.Delay.ShouldBe(TimeSpan.FromMinutes(30), Slack);
        }
    }

    [Fact]
    public async Task An_order_with_no_deadline_waits_as_long_as_it_always_did()
    {
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: new SteppedClock(Start));
        await using (provider)
        {
            Guid orderId = await AwaitPaymentAsync(harness, heldUntil: null, limit: null);

            Timer timer = Timers(harness, orderId).ShouldHaveSingleItem();
            timer.ArmedFor.ShouldBeNull();
            timer.Delay.ShouldBe(OrderFulfilmentSaga.PaymentTimeoutDelay, Slack);
        }
    }

    [Fact]
    public async Task A_deadline_already_past_when_the_stock_is_reserved_fires_at_once()
    {
        // The stock took longer than the hold: nobody waits a negative time, and nobody waits the default either.
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(
            clock: new SteppedClock(Deadline.AddMinutes(1)));
        await using (provider)
        {
            var orderId = Guid.CreateVersion7();

            await Publish(harness, Placed(orderId, Deadline, Limit));
            await Publish(harness, SagaContracts.StockReserved(orderId));

            (await Consumed<PaymentAuthorisationExpired>(harness, m => m.ArmedFor == Deadline)).ShouldBeTrue(
                "the expiry is delivered by the scheduler itself, and no test publishes it");
        }
    }

    [Fact]
    public async Task An_expiry_armed_for_another_instant_changes_nothing_while_the_payment_is_awaited()
    {
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: new SteppedClock(Start));
        await using (provider)
        {
            Guid orderId = await AwaitPaymentAsync(harness);

            await Publish(harness, new PaymentAuthorisationExpired(orderId) { ArmedFor = Deadline.AddMinutes(-5) });

            ConsumeFaults<PaymentAuthorisationExpired>(harness).ShouldAllBe(e => e == null);
            (await NotYetSent<ReleaseStock>(harness, m => m.OrderId == orderId)).ShouldBeFalse();
            (await Saga(harness).Exists(orderId, x => x.AwaitingPayment)).ShouldNotBeNull();
        }
    }

    [Fact]
    public async Task The_wait_in_compensation_is_the_usual_one_and_only_its_own_expiry_ends_it()
    {
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: new SteppedClock(Start));
        await using (provider)
        {
            Guid orderId = await AwaitPaymentAsync(harness);
            await Publish(
                harness,
                SagaContracts.OrderCancelled(orderId, Customer, CancelReasons.CustomerRequest));

            // Two timers now: the hold's, which nothing recalls (ADR-021), and the one this wait is bounded by.
            (await Sent<ReleaseStock>(harness, m => m.OrderId == orderId)).ShouldBeTrue();
            DateTimeOffset ends = Start + OrderFulfilmentSaga.PaymentTimeoutDelay;
            Timer second = Timers(harness, orderId).Single(t => t.ArmedFor != Deadline);
            second.ArmedFor.ShouldBe(ends);
            second.Delay.ShouldBe(OrderFulfilmentSaga.PaymentTimeoutDelay, Slack);

            await Publish(harness, SagaContracts.StockReleased(orderId));
            await Publish(harness, new PaymentAuthorisationExpired(orderId) { ArmedFor = Deadline });
            (await Saga(harness).Exists(orderId, x => x.Compensating)).ShouldNotBeNull(
                "the hold's own timer says nothing about how long Payments may still answer");
        }
    }

    [Fact]
    public async Task The_expiry_armed_on_entering_compensation_ends_that_wait()
    {
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: new SteppedClock(Start));
        await using (provider)
        {
            Guid orderId = await AwaitPaymentAsync(harness);
            await Publish(
                harness,
                SagaContracts.OrderCancelled(orderId, Customer, CancelReasons.CustomerRequest));
            await Publish(harness, SagaContracts.StockReleased(orderId));

            await Publish(
                harness,
                new PaymentAuthorisationExpired(orderId)
                {
                    ArmedFor = Start + OrderFulfilmentSaga.PaymentTimeoutDelay
                });

            (await Saga(harness).NotExists(orderId)).ShouldBeNull();
        }
    }

    [Fact]
    public async Task The_deadlines_expiry_asks_whether_the_price_still_stands_and_bounds_the_answer()
    {
        SteppedClock clock = new(Start);
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: clock);
        await using (provider)
        {
            Guid orderId = await AskWhetherThePriceStandsAsync(harness, clock);

            // Half an hour is left to the limit, so the backstop is the usual wait.
            DateTimeOffset ends = Deadline + OrderFulfilmentSaga.PaymentTimeoutDelay;
            Timers(harness, orderId)[^1].ArmedFor.ShouldBe(ends);
            (await NotYetSent<ReleaseStock>(harness, m => m.OrderId == orderId)).ShouldBeFalse();
            (await Saga(harness).Exists(orderId, x => x.AwaitingPayment)).ShouldNotBeNull();
        }
    }

    [Fact]
    public async Task The_backstop_never_runs_past_the_orders_limit()
    {
        SteppedClock clock = new(Start);
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: clock);
        await using (provider)
        {
            DateTimeOffset limit = Deadline.AddMinutes(4);
            Guid orderId = await AskWhetherThePriceStandsAsync(harness, clock, limit);

            Timer backstop = Timers(harness, orderId)[^1];
            backstop.ArmedFor.ShouldBe(limit);
            backstop.Delay.ShouldBe(TimeSpan.FromMinutes(4), Slack);
        }
    }

    [Fact]
    public async Task An_extended_hold_moves_the_wait_and_asks_for_the_same_payment_once()
    {
        SteppedClock clock = new(Start);
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: clock);
        await using (provider)
        {
            Guid orderId = await AskWhetherThePriceStandsAsync(harness, clock);
            DateTimeOffset extended = Deadline.AddMinutes(20);

            await Publish(harness, SagaContracts.OrderPriceHoldExtended(orderId, extended));

            (await Sent<AuthorisePayment>(harness, m => m.OrderId == orderId && m.Attempt == 1)).ShouldBeTrue();
            Timer timer = Timers(harness, orderId)[^1];
            timer.ArmedFor.ShouldBe(extended);
            timer.Delay.ShouldBe(TimeSpan.FromMinutes(20), Slack);

            // The same news under another message id, which no inbox would recognise.
            int armed = Timers(harness, orderId).Count;
            await Publish(harness, SagaContracts.OrderPriceHoldExtended(orderId, extended));

            Timers(harness, orderId).Count.ShouldBe(armed);
            AuthorisePayment[] asked = Asked(harness, orderId);
            asked.Length.ShouldBe(2, "the first request and the one for the extension");
            asked[1].Amount.ShouldBe(asked[0].Amount);
        }
    }

    [Fact]
    public async Task An_extended_holds_own_end_asks_again()
    {
        SteppedClock clock = new(Start);
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: clock);
        await using (provider)
        {
            Guid orderId = await AskWhetherThePriceStandsAsync(harness, clock);
            DateTimeOffset extended = Deadline.AddMinutes(20);
            await Publish(harness, SagaContracts.OrderPriceHoldExtended(orderId, extended));

            clock.Now = extended;
            await Publish(harness, new PaymentAuthorisationExpired(orderId) { ArmedFor = extended });

            harness.Sent.Select<CheckHeldPrices>(Spent()).Count().ShouldBe(2);
            (await NotYetSent<ReleaseStock>(harness, m => m.OrderId == orderId)).ShouldBeFalse();
        }
    }

    [Fact]
    public async Task A_check_nobody_answers_ends_as_a_payment_timeout()
    {
        SteppedClock clock = new(Start);
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: clock);
        await using (provider)
        {
            Guid orderId = await AskWhetherThePriceStandsAsync(harness, clock);
            DateTimeOffset backstop = Deadline + OrderFulfilmentSaga.PaymentTimeoutDelay;

            clock.Now = backstop;
            await Publish(harness, new PaymentAuthorisationExpired(orderId) { ArmedFor = backstop });

            await ShouldHaveTimedOutAsync(harness, orderId);
            Timers(harness, orderId)[^1].ArmedFor.ShouldBe(backstop + OrderFulfilmentSaga.PaymentTimeoutDelay);
        }
    }

    [Fact]
    public async Task Prices_that_moved_on_a_cancelled_order_end_the_wait_as_a_payment_timeout()
    {
        SteppedClock clock = new(Start);
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: clock);
        await using (provider)
        {
            Guid orderId = await AskWhetherThePriceStandsAsync(harness, clock);
            await Publish(harness, SagaContracts.StockReleased(orderId));

            await Publish(harness, SagaContracts.OrderPricesMoved(orderId));

            (await NotYetSent<EndPaymentAttempt>(harness, m => m.OrderId == orderId)).ShouldBeFalse(
                "the cancellation has Payments end the attempt itself");
            await ShouldHaveTimedOutAsync(harness, orderId);
        }
    }

    [Fact]
    public async Task An_answer_for_another_attempt_or_to_no_question_changes_nothing()
    {
        SteppedClock clock = new(Start);
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: clock);
        await using (provider)
        {
            Guid orderId = await AwaitPaymentAsync(harness);
            await Publish(harness, SagaContracts.OrderPricesMoved(orderId));
            await Publish(harness, SagaContracts.OrderPriceHoldExtended(orderId, Deadline.AddMinutes(20), attempt: 2));

            Timers(harness, orderId).ShouldHaveSingleItem();
            (await NotYetSent<ReleaseStock>(harness, m => m.OrderId == orderId)).ShouldBeFalse();
            (await Saga(harness).Exists(orderId, x => x.AwaitingPayment)).ShouldNotBeNull();
        }
    }

    [Fact]
    [Covers("AwaitingConfirmation", "OrderPriceHoldExtended")]
    [Covers("AwaitingConfirmation", "OrderPricesMoved")]
    [Covers("Confirmed", "OrderPriceHoldExtended")]
    [Covers("Confirmed", "OrderPricesMoved")]
    public async Task A_payment_authorised_while_the_prices_are_compared_goes_on_and_the_answer_is_ignored()
    {
        SteppedClock clock = new(Start);
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: clock);
        await using (provider)
        {
            Guid orderId = await AskWhetherThePriceStandsAsync(harness, clock);

            await Publish(harness, SagaContracts.PaymentAuthorised(orderId, "psp-ref-held"));
            (await Sent<ConfirmOrder>(harness, m => m.OrderId == orderId)).ShouldBeTrue();
            await AnswersAreIgnoredAsync(harness, orderId);
            (await Saga(harness).Exists(orderId, x => x.AwaitingConfirmation)).ShouldNotBeNull();

            await Publish(harness, SagaContracts.OrderConfirmed(orderId, Customer));
            await AnswersAreIgnoredAsync(harness, orderId);
            (await Saga(harness).Exists(orderId, x => x.Confirmed)).ShouldNotBeNull();
        }
    }

    [Fact]
    [Covers("Compensating", "OrderPriceHoldExtended")]
    [Covers("Compensating", "OrderPricesMoved")]
    public async Task A_payment_declined_while_the_prices_are_compared_compensates_and_the_answer_is_ignored()
    {
        SteppedClock clock = new(Start);
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: clock);
        await using (provider)
        {
            Guid orderId = await AskWhetherThePriceStandsAsync(harness, clock);

            await Publish(harness, SagaContracts.PaymentDeclined(orderId, "do_not_honour"));
            await AnswersAreIgnoredAsync(harness, orderId);

            (await Saga(harness).Exists(orderId, x => x.Compensating)).ShouldNotBeNull();
            await Publish(harness, SagaContracts.StockReleased(orderId));
            (await Sent<CancelOrder>(harness, m => m.OrderId == orderId && m.Reason == CancelReasons.PaymentDeclined))
                .ShouldBeTrue();
        }
    }

    [Fact]
    public async Task An_answer_that_finds_no_saga_is_discarded()
    {
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: new SteppedClock(Start));
        await using (provider)
            await AnswersAreIgnoredAsync(harness, Guid.CreateVersion7());
    }

    [Fact]
    public async Task An_order_whose_stock_was_released_asks_nothing_when_its_deadline_comes()
    {
        // Its cancellation was observed (§9.6), so an extension would hold a price nobody will pay.
        SteppedClock clock = new(Start);
        (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: clock);
        await using (provider)
        {
            Guid orderId = await AwaitPaymentAsync(harness);
            await Publish(harness, SagaContracts.StockReleased(orderId));

            clock.Now = Deadline;
            await Publish(harness, new PaymentAuthorisationExpired(orderId) { ArmedFor = Deadline });

            (await Sent<ReleaseStock>(harness, m => m.OrderId == orderId)).ShouldBeTrue();
            (await NotYetSent<CheckHeldPrices>(harness, m => m.OrderId == orderId)).ShouldBeFalse();
        }
    }

    /// <summary>An order whose deadline has come, with <c>CheckHeldPrices</c> out for it.</summary>
    private static async Task<Guid> AskWhetherThePriceStandsAsync(
        ITestHarness harness,
        SteppedClock clock,
        DateTimeOffset? limit = null)
    {
        Guid orderId = await AwaitPaymentAsync(harness, Deadline, limit ?? Limit);

        clock.Now = Deadline;
        await Publish(harness, new PaymentAuthorisationExpired(orderId) { ArmedFor = Deadline });
        (await Sent<CheckHeldPrices>(harness, m => m.OrderId == orderId && m.Attempt == 1)).ShouldBeTrue();

        return orderId;
    }

    private static async Task ShouldHaveTimedOutAsync(ITestHarness harness, Guid orderId)
    {
        (await Sent<ReleaseStock>(harness, m => m.OrderId == orderId)).ShouldBeTrue();
        (await Saga(harness).Exists(orderId, x => x.Compensating)).ShouldNotBeNull();

        await Publish(harness, SagaContracts.StockReleased(orderId));
        (await Sent<CancelOrder>(harness, m => m.OrderId == orderId && m.Reason == CancelReasons.PaymentTimeout))
            .ShouldBeTrue();
    }

    private static async Task AnswersAreIgnoredAsync(ITestHarness harness, Guid orderId)
    {
        int asked = Asked(harness, orderId).Length;

        await Publish(harness, SagaContracts.OrderPriceHoldExtended(orderId, Deadline.AddMinutes(20)));
        await Publish(harness, SagaContracts.OrderPricesMoved(orderId));

        ConsumeFaults<OrderPriceHoldExtended>(harness).ShouldAllBe(e => e == null);
        ConsumeFaults<OrderPricesMoved>(harness).ShouldAllBe(e => e == null);
        Asked(harness, orderId).Length.ShouldBe(asked);
    }

    private static AuthorisePayment[] Asked(ITestHarness harness, Guid orderId) =>
    [
        .. harness.Sent
            .Select<AuthorisePayment>(m => m.Context.Message.OrderId == orderId, Spent())
            .Select(m => m.Context.Message)
    ];

    private static async Task<Guid> AwaitPaymentAsync(ITestHarness harness) =>
        await AwaitPaymentAsync(harness, Deadline, Limit);

    private static async Task<Guid> AwaitPaymentAsync(
        ITestHarness harness,
        DateTimeOffset? heldUntil,
        DateTimeOffset? limit)
    {
        var orderId = Guid.CreateVersion7();

        await Publish(harness, Placed(orderId, heldUntil, limit));
        await Publish(harness, SagaContracts.StockReserved(orderId));
        (await Sent<AuthorisePayment>(harness, m => m.OrderId == orderId)).ShouldBeTrue();
        (await Saga(harness).Exists(orderId, x => x.AwaitingPayment)).ShouldNotBeNull();

        return orderId;
    }

    private static OrderPlaced Placed(Guid orderId, DateTimeOffset? heldUntil, DateTimeOffset? limit) =>
        SagaContracts.OrderPlaced(orderId, Customer) with { PriceHeldUntil = heldUntil, PriceLimit = limit };

    /// <summary>Every payment timer the saga armed, in order; a test's own publishes are not sends.</summary>
    private static IReadOnlyList<Timer> Timers(ITestHarness harness, Guid orderId) =>
    [
        .. harness.Sent
            .Select<PaymentAuthorisationExpired>(m => m.Context.Message.OrderId == orderId, Spent())
            .Select(m => new Timer(m.Context.Message.ArmedFor, m.Context.Delay ?? TimeSpan.Zero))
    ];

    private static ISagaStateMachineTestHarness<OrderFulfilmentSaga, OrderFulfilmentState> Saga(
        ITestHarness harness) =>
        harness.GetSagaStateMachineHarness<OrderFulfilmentSaga, OrderFulfilmentState>();

    private sealed record Timer(DateTimeOffset? ArmedFor, TimeSpan Delay);
}

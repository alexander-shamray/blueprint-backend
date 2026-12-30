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

/// <summary>§9.6's two waits of an order whose price changed: for its payment to end, and for its new price.</summary>
/// <remarks>The clock is the test's, so a timer reads as the instant it was armed for (§9.6).</remarks>
[Collection(nameof(OrderFulfilmentSagaCollection))]
public class OrderFulfilmentSagaRepricingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Deadline = Start.AddMinutes(30);

    private static readonly DateTimeOffset Limit = Start.AddMinutes(60);

    /// <summary>When the new price of the second attempt stops being held.</summary>
    private static readonly DateTimeOffset NewDeadline = Start.AddMinutes(50);

    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Prices_that_moved_have_payments_end_the_attempt_and_nothing_else_happens_yet()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.EndingPaymentAsync();

        (await Sent<EndPaymentAttempt>(run.Harness, m => m.OrderId == orderId && m.Attempt == 1)).ShouldBeTrue();
        run.EndTimer(orderId).ArmedFor.ShouldBe(Deadline + OrderFulfilmentSaga.PaymentEndTimeoutDelay);
        run.EndTimer(orderId).Delay.ShouldBe(OrderFulfilmentSaga.PaymentEndTimeoutDelay, Slack);
        (await NotYetSent<RepriceOrder>(run.Harness, m => m.OrderId == orderId)).ShouldBeFalse(
            "the customer may still pay the first attempt (ADR-413)");
        (await NotYetSent<ReleaseStock>(run.Harness, m => m.OrderId == orderId)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(240, 240)]
    [InlineData(30, 60)]
    public async Task The_wait_for_the_end_runs_to_the_orders_limit_and_never_under_a_minute(int left, int waits)
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.EndingPaymentAsync(Deadline.AddSeconds(left));

        run.EndTimer(orderId).ArmedFor.ShouldBe(Deadline.AddSeconds(waits));
    }

    [Fact]
    [Covers("EndingPayment", "PaymentTimeout.Received")]
    [Covers("EndingPayment", "PriceTimeout.Received")]
    [Covers("EndingPayment", "OrderPriceHoldExtended")]
    [Covers("EndingPayment", "OrderPricesMoved")]
    [Covers("EndingPayment", "OrderPriceProposed")]
    [Covers("EndingPayment", "OrderRepriced")]
    public async Task Late_arrivals_change_nothing_while_the_payment_is_being_ended()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.EndingPaymentAsync();

        await run.LateAnswersAsync(orderId);
        await run.PublishAsync(new PaymentAuthorisationExpired(orderId) { ArmedFor = Deadline });
        await run.PublishAsync(new PriceWaitExpired(orderId) { ArmedFor = Limit });
        await run.PublishAsync(new PaymentEndExpired(orderId) { ArmedFor = Deadline });
        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId, attempt: 0));

        await run.ShouldRestInAsync(orderId, x => x.EndingPayment);
        (await NotYetSent<RepriceOrder>(run.Harness, m => m.OrderId == orderId)).ShouldBeFalse();
        (await NotYetSent<ReleaseStock>(run.Harness, m => m.OrderId == orderId)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_customer_who_paid_first_goes_on_at_the_held_price()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.EndingPaymentAsync();

        await run.PublishAsync(SagaContracts.PaymentAuthorised(orderId, "psp-first"));

        (await Sent<ConfirmOrder>(run.Harness, m => m.OrderId == orderId)).ShouldBeTrue();
        await run.ShouldRestInAsync(orderId, x => x.AwaitingConfirmation);
        (await NotYetSent<RepriceOrder>(run.Harness, m => m.OrderId == orderId)).ShouldBeFalse();
    }

    [Fact]
    [Covers("EndingPayment", "PaymentDeclined")]
    public async Task A_decline_that_was_already_the_verdict_compensates_and_owes_nothing()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.EndingPaymentAsync();

        await run.PublishAsync(SagaContracts.PaymentDeclined(orderId, "do_not_honour"));

        await run.ShouldEndWithTheStockAsync(orderId, CancelReasons.PaymentDeclined);
    }

    [Fact]
    public async Task An_ended_attempt_has_the_order_priced_for_the_next_and_bounds_the_answer_by_its_limit()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.AwaitingPriceAsync();

        (await Sent<RepriceOrder>(run.Harness, m => m.OrderId == orderId && m.Attempt == 2)).ShouldBeTrue();
        run.PriceTimer(orderId).ArmedFor.ShouldBe(Limit);
        run.PriceTimer(orderId).Delay.ShouldBe(Limit - Deadline, Slack);
        (await NotYetSent<AuthorisePayment>(run.Harness, m => m.OrderId == orderId && m.Attempt == 2))
            .ShouldBeFalse("the order has no new price yet");
    }

    [Fact]
    public async Task An_end_payments_never_reports_is_a_payment_timeout_and_a_late_report_settles_it()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.EndingPaymentAsync();
        DateTimeOffset ends = Deadline + OrderFulfilmentSaga.PaymentEndTimeoutDelay;

        run.Clock.Now = ends;
        await run.PublishAsync(new PaymentEndExpired(orderId) { ArmedFor = ends });

        await run.ShouldRestInAsync(orderId, x => x.Compensating);
        run.PaymentTimer(orderId).ArmedFor.ShouldBe(ends + OrderFulfilmentSaga.PaymentTimeoutDelay);
        await run.PublishAsync(SagaContracts.StockReleased(orderId));
        (await Sent<CancelOrder>(
            run.Harness,
            m => m.OrderId == orderId && m.Reason == CancelReasons.PaymentTimeout)).ShouldBeTrue();

        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId, attempt: 0));
        await run.ShouldRestInAsync(orderId, x => x.Compensating);
        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId));
        (await run.Saga.NotExists(orderId)).ShouldBeNull("both halves are settled");
    }

    [Fact]
    public async Task Money_that_lands_after_the_end_timed_out_is_reviewed_as_any_late_money_is()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.EndingPaymentAsync();
        DateTimeOffset ends = Deadline + OrderFulfilmentSaga.PaymentEndTimeoutDelay;
        run.Clock.Now = ends;
        await run.PublishAsync(new PaymentEndExpired(orderId) { ArmedFor = ends });

        await run.PublishAsync(SagaContracts.PaymentAuthorised(orderId, "psp-late"));

        (await Sent<FlagOrderForReview>(
            run.Harness,
            m => m.OrderId == orderId && m.Reason == ReviewReasons.PaymentAuthorisedDuringCompensation))
            .ShouldBeTrue();
    }

    [Fact]
    [Covers("Compensating", "PaymentEndTimeout.Received")]
    [Covers("Compensating", "PriceTimeout.Received")]
    [Covers("Compensating", "OrderPriceProposed")]
    [Covers("Compensating", "OrderRepriced")]
    public async Task A_cancellation_while_the_payment_is_ended_waits_for_payments_and_for_nothing_else()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.EndingPaymentAsync();

        await run.PublishAsync(SagaContracts.OrderCancelled(orderId, Customer, CancelReasons.CustomerRequest));

        await run.ShouldRestInAsync(orderId, x => x.Compensating);
        run.PaymentTimer(orderId).ArmedFor.ShouldBe(Deadline + OrderFulfilmentSaga.PaymentTimeoutDelay);
        await run.PublishAsync(SagaContracts.StockReleased(orderId));
        await run.PublishAsync(
            new PaymentEndExpired(orderId) { ArmedFor = Deadline + OrderFulfilmentSaga.PaymentEndTimeoutDelay });
        await run.PublishAsync(new PriceWaitExpired(orderId) { ArmedFor = Limit });
        await run.LateAnswersAsync(orderId);
        await run.ShouldRestInAsync(orderId, x => x.Compensating);
        (await NotYetSent<AuthorisePayment>(run.Harness, m => m.OrderId == orderId && m.Attempt == 2))
            .ShouldBeFalse();

        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId));
        (await run.Saga.NotExists(orderId)).ShouldBeNull("Payments' answer is the last thing owed");
    }

    [Fact]
    [Covers("EndingPayment", "StockReleased")]
    public async Task An_order_whose_stock_was_released_as_its_payment_ended_starts_no_other()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.EndingPaymentAsync();
        await run.PublishAsync(SagaContracts.StockReleased(orderId));
        await run.ShouldRestInAsync(orderId, x => x.EndingPayment);

        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId));

        (await NotYetSent<RepriceOrder>(run.Harness, m => m.OrderId == orderId)).ShouldBeFalse();
        await run.ShouldEndWithTheStockAsync(orderId, CancelReasons.PaymentTimeout);
    }

    [Fact]
    public async Task Money_taken_on_a_cancelled_order_as_its_payment_ended_is_reviewed_and_not_confirmed()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.EndingPaymentAsync();
        await run.PublishAsync(SagaContracts.StockReleased(orderId));

        await run.PublishAsync(SagaContracts.PaymentAuthorised(orderId, "psp-cancelled"));

        (await Sent<FlagOrderForReview>(
            run.Harness,
            m => m.OrderId == orderId && m.Reason == ReviewReasons.PaymentAuthorisedDuringCompensation))
            .ShouldBeTrue();
        (await NotYetSent<ConfirmOrder>(run.Harness, m => m.OrderId == orderId)).ShouldBeFalse();
        await run.ShouldRestInAsync(orderId, x => x.EndingPayment);
    }

    [Fact]
    public async Task A_price_put_to_the_customer_is_waited_for_until_it_expires()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.AwaitingPriceAsync();
        DateTimeOffset expires = Deadline.AddMinutes(12);

        await run.PublishAsync(SagaContracts.OrderPriceProposed(orderId, expires));

        run.PriceTimer(orderId).ArmedFor.ShouldBe(expires);
        run.PriceTimer(orderId).Delay.ShouldBe(TimeSpan.FromMinutes(12), Slack);

        // The backstop it replaced still arrives.
        await run.PublishAsync(new PriceWaitExpired(orderId) { ArmedFor = Limit });
        (await NotYetSent<ExpirePriceWait>(run.Harness, m => m.OrderId == orderId)).ShouldBeFalse();
        await run.ShouldRestInAsync(orderId, x => x.AwaitingPrice);
    }

    [Fact]
    public async Task A_repriced_order_is_paid_for_anew_at_exactly_its_new_amount()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.AwaitingPriceAsync();

        await run.PublishAsync(SagaContracts.OrderRepriced(orderId, NewDeadline));

        AuthorisePayment asked = run.Asked(orderId)[^1];
        asked.Attempt.ShouldBe(2);
        asked.Amount.ShouldBe(SagaContracts.RepricedAuthorisation, "Payments refuses any other amount (ADR-413)");
        run.PaymentTimer(orderId).ArmedFor.ShouldBe(NewDeadline);
        await run.ShouldRestInAsync(orderId, x => x.AwaitingPayment);

        OrderFulfilmentState saga = run.Instance(orderId);
        saga.Total.ShouldBe(SagaContracts.RepricedTotal);
        saga.PaymentAttempt.ShouldBe(2);
        saga.PriceHeldUntil.ShouldBe(NewDeadline);
        saga.PriceCheckPending.ShouldBeFalse();
        saga.PaymentVerdictOutstanding.ShouldBeTrue();
    }

    [Fact]
    [Covers("AwaitingPayment", "PaymentAttemptEnded")]
    [Covers("AwaitingPayment", "OrderPriceProposed")]
    [Covers("AwaitingPayment", "OrderRepriced")]
    [Covers("AwaitingPayment", "PaymentEndTimeout.Received")]
    [Covers("AwaitingPayment", "PriceTimeout.Received")]
    public async Task What_the_first_attempt_left_behind_changes_nothing_for_the_second()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.SecondAttemptAsync();

        await run.LateAnswersAsync(orderId);
        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId));
        await run.PublishAsync(new PaymentAuthorisationExpired(orderId) { ArmedFor = Deadline });
        await run.PublishAsync(
            new PaymentEndExpired(orderId) { ArmedFor = Deadline + OrderFulfilmentSaga.PaymentEndTimeoutDelay });
        await run.PublishAsync(new PriceWaitExpired(orderId) { ArmedFor = Limit });

        await run.ShouldRestInAsync(orderId, x => x.AwaitingPayment);
        run.Asked(orderId).Length.ShouldBe(2, "one request an attempt");
        (await NotYetSent<ReleaseStock>(run.Harness, m => m.OrderId == orderId)).ShouldBeFalse();
    }

    [Fact]
    [Covers("AwaitingConfirmation", "PaymentAttemptEnded")]
    [Covers("AwaitingConfirmation", "OrderPriceProposed")]
    [Covers("AwaitingConfirmation", "OrderRepriced")]
    [Covers("Confirmed", "PaymentAttemptEnded")]
    [Covers("Confirmed", "OrderPriceProposed")]
    [Covers("Confirmed", "OrderRepriced")]
    public async Task What_the_first_attempt_left_behind_changes_nothing_for_a_paid_order()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.SecondAttemptAsync();

        await run.PublishAsync(SagaContracts.PaymentAuthorised(orderId, "psp-second"));
        await run.LateAnswersAsync(orderId);
        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId));
        await run.ShouldRestInAsync(orderId, x => x.AwaitingConfirmation);

        await run.PublishAsync(SagaContracts.OrderConfirmed(orderId, Customer));
        await run.LateAnswersAsync(orderId);
        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId));
        await run.ShouldRestInAsync(orderId, x => x.Confirmed);
    }

    [Fact]
    public async Task A_second_attempts_deadline_extends_it_as_the_firsts_did()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.SecondAttemptAsync();
        await run.AskWhetherThePriceStandsAsync(orderId, NewDeadline, attempt: 2);
        DateTimeOffset extended = NewDeadline.AddMinutes(8);

        await run.PublishAsync(SagaContracts.OrderPriceHoldExtended(orderId, extended, attempt: 2));

        run.Asked(orderId)[^1].Attempt.ShouldBe(2);
        run.Asked(orderId)[^1].Amount.ShouldBe(SagaContracts.RepricedAuthorisation);
        run.PaymentTimer(orderId).ArmedFor.ShouldBe(extended);
        await run.ShouldRestInAsync(orderId, x => x.AwaitingPayment);
    }

    [Fact]
    public async Task A_price_that_changes_again_ends_the_second_attempt_and_asks_for_a_third()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.SecondAttemptAsync();
        await run.AskWhetherThePriceStandsAsync(orderId, NewDeadline, attempt: 2);

        await run.PublishAsync(SagaContracts.OrderPricesMoved(orderId, attempt: 2));
        (await Sent<EndPaymentAttempt>(run.Harness, m => m.OrderId == orderId && m.Attempt == 2)).ShouldBeTrue();

        // The first attempt's end, delivered again, is no word on the second's.
        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId));
        (await NotYetSent<RepriceOrder>(run.Harness, m => m.OrderId == orderId && m.Attempt == 3)).ShouldBeFalse();

        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId, attempt: 2));
        (await Sent<RepriceOrder>(run.Harness, m => m.OrderId == orderId && m.Attempt == 3)).ShouldBeTrue();
        await run.ShouldRestInAsync(orderId, x => x.AwaitingPrice);
    }

    [Fact]
    public async Task An_expired_question_is_the_orders_to_close_and_its_silence_is_bounded_once()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.AwaitingPriceAsync();
        run.Clock.Now = Limit;
        await run.PublishAsync(new PriceWaitExpired(orderId) { ArmedFor = Limit });

        (await Sent<ExpirePriceWait>(run.Harness, m => m.OrderId == orderId && m.Attempt == 1)).ShouldBeTrue();
        DateTimeOffset backstop = Limit + OrderFulfilmentSaga.PaymentTimeoutDelay;
        run.PriceTimer(orderId).ArmedFor.ShouldBe(backstop);
        await run.ShouldRestInAsync(orderId, x => x.AwaitingPrice);

        // A question that surfaces now is one the order is already closing, so it moves nothing.
        await run.PublishAsync(SagaContracts.OrderPriceProposed(orderId, Limit.AddMinutes(-10)));
        run.PriceTimer(orderId).ArmedFor.ShouldBe(backstop);

        run.Clock.Now = backstop;
        await run.PublishAsync(new PriceWaitExpired(orderId) { ArmedFor = backstop });
        await run.ShouldEndWithTheStockAsync(orderId, CancelReasons.PaymentTimeout);
    }

    [Fact]
    public async Task An_acceptance_that_beat_the_expiry_still_starts_its_payment()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.AwaitingPriceAsync();
        DateTimeOffset expires = Deadline.AddMinutes(12);
        await run.PublishAsync(SagaContracts.OrderPriceProposed(orderId, expires));
        run.Clock.Now = expires;
        await run.PublishAsync(new PriceWaitExpired(orderId) { ArmedFor = expires });

        await run.PublishAsync(SagaContracts.OrderRepriced(orderId, NewDeadline));

        run.Asked(orderId)[^1].Attempt.ShouldBe(2);
        await run.ShouldRestInAsync(orderId, x => x.AwaitingPayment);
        run.Instance(orderId).PriceCheckPending.ShouldBeFalse("the next deadline has to ask again");
    }

    [Theory]
    [InlineData(CancelReasons.CustomerRequest)]
    [InlineData(CancelReasons.PriceDeclined)]
    [InlineData(CancelReasons.PriceUnanswered)]
    public async Task A_cancellation_while_the_price_is_open_waits_for_the_stock_alone(string reason)
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.AwaitingPriceAsync();
        await run.PublishAsync(SagaContracts.OrderPriceProposed(orderId, Deadline.AddMinutes(12)));

        await run.PublishAsync(SagaContracts.OrderCancelled(orderId, Customer, reason));

        await run.ShouldEndWithTheStockAsync(orderId, reason);
    }

    [Fact]
    [Covers("AwaitingPrice", "StockReleased")]
    public async Task An_order_whose_stock_was_released_as_its_price_was_accepted_starts_no_payment()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.AwaitingPriceAsync();
        await run.PublishAsync(SagaContracts.StockReleased(orderId));
        await run.ShouldRestInAsync(orderId, x => x.AwaitingPrice);

        await run.PublishAsync(SagaContracts.OrderRepriced(orderId, NewDeadline));

        run.Asked(orderId).ShouldHaveSingleItem("only the first attempt was ever asked for");
        await run.ShouldEndWithTheStockAsync(orderId, CancelReasons.PaymentTimeout);
    }

    [Fact]
    [Covers("EndingPayment", "StockReserved")]
    [Covers("AwaitingPrice", "StockReserved")]
    [Covers("AwaitingPayment", "StockReserved")]
    [Covers("AwaitingConfirmation", "StockReserved")]
    [Covers("Confirmed", "StockReserved")]
    public async Task A_reservation_answered_again_changes_nothing_in_any_state_after_it()
    {
        // Inventory raises its answer anew for a ReserveStock it is handed twice, so no inbox knows the message id.
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.EndingPaymentAsync();

        await run.PublishAsync(SagaContracts.StockReserved(orderId));
        await run.ShouldRestInAsync(orderId, x => x.EndingPayment);

        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId));
        await run.PublishAsync(SagaContracts.StockReserved(orderId));
        await run.ShouldRestInAsync(orderId, x => x.AwaitingPrice);

        await run.PublishAsync(SagaContracts.OrderRepriced(orderId, NewDeadline));
        await run.PublishAsync(SagaContracts.StockReserved(orderId));
        await run.ShouldRestInAsync(orderId, x => x.AwaitingPayment);

        await run.PublishAsync(SagaContracts.PaymentAuthorised(orderId, "psp-second"));
        await run.PublishAsync(SagaContracts.StockReserved(orderId));
        await run.ShouldRestInAsync(orderId, x => x.AwaitingConfirmation);

        await run.PublishAsync(SagaContracts.OrderConfirmed(orderId, Customer));
        await run.PublishAsync(SagaContracts.StockReserved(orderId));
        await run.ShouldRestInAsync(orderId, x => x.Confirmed);

        // One for each attempt: no answer given again asked for a payment.
        run.Harness.Sent.Select<AuthorisePayment>(Spent()).Count(m => m.Context.Message.OrderId == orderId).ShouldBe(2);
    }

    [Fact]
    [Covers("AwaitingPrice", "PaymentTimeout.Received")]
    [Covers("AwaitingPrice", "PaymentEndTimeout.Received")]
    [Covers("AwaitingPrice", "PaymentAttemptEnded")]
    [Covers("AwaitingPrice", "OrderPriceHoldExtended")]
    [Covers("AwaitingPrice", "OrderPricesMoved")]
    public async Task What_the_ended_attempt_left_behind_changes_nothing_while_the_price_is_open()
    {
        await using Run run = await Run.StartAsync();
        Guid orderId = await run.AwaitingPriceAsync();

        await run.PublishAsync(new PaymentAuthorisationExpired(orderId) { ArmedFor = Deadline });
        await run.PublishAsync(
            new PaymentEndExpired(orderId) { ArmedFor = Deadline + OrderFulfilmentSaga.PaymentEndTimeoutDelay });
        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId));
        await run.PublishAsync(SagaContracts.OrderPriceHoldExtended(orderId, NewDeadline));
        await run.PublishAsync(SagaContracts.OrderPricesMoved(orderId));
        await run.PublishAsync(SagaContracts.OrderRepriced(orderId, NewDeadline, attempt: 1));

        await run.ShouldRestInAsync(orderId, x => x.AwaitingPrice);
        run.Harness.Sent.Select<RepriceOrder>(Spent()).Count().ShouldBe(1);
        run.Asked(orderId).ShouldHaveSingleItem();
        (await NotYetSent<ReleaseStock>(run.Harness, m => m.OrderId == orderId)).ShouldBeFalse();
    }

    [Fact]
    public async Task An_end_or_a_price_that_finds_no_saga_is_discarded()
    {
        await using Run run = await Run.StartAsync();
        var orderId = Guid.CreateVersion7();

        await run.PublishAsync(SagaContracts.PaymentAttemptEnded(orderId));
        await run.LateAnswersAsync(orderId);
    }

    private sealed record Timer(DateTimeOffset? ArmedFor, TimeSpan Delay);

    /// <summary>One harness, the clock its saga reads, and the ways to the states under test.</summary>
    private sealed class Run(ServiceProvider provider, ITestHarness harness, SteppedClock clock) : IAsyncDisposable
    {
        public ITestHarness Harness => harness;

        public SteppedClock Clock => clock;

        public ISagaStateMachineTestHarness<OrderFulfilmentSaga, OrderFulfilmentState> Saga =>
            harness.GetSagaStateMachineHarness<OrderFulfilmentSaga, OrderFulfilmentState>();

        public static async Task<Run> StartAsync()
        {
            SteppedClock clock = new(Start);
            (ServiceProvider provider, ITestHarness harness) = await StartHarnessAsync(clock: clock);

            return new Run(provider, harness, clock);
        }

        public ValueTask DisposeAsync() => provider.DisposeAsync();

        /// <summary>Publishes, and fails on a fault: nothing sent here is an arrival the saga may refuse.</summary>
        public async Task PublishAsync<T>(T message)
            where T : class
        {
            await OrderFulfilmentSagaHarness.Publish(harness, message);
            ConsumeFaults<T>(harness).ShouldAllBe(e => e == null);
        }

        public async Task<Guid> EndingPaymentAsync(DateTimeOffset? limit = null)
        {
            var orderId = Guid.CreateVersion7();
            await PublishAsync(
                SagaContracts.OrderPlaced(orderId, Customer) with
                {
                    PriceHeldUntil = Deadline,
                    PriceLimit = limit ?? Limit
                });
            await PublishAsync(SagaContracts.StockReserved(orderId));
            await AskWhetherThePriceStandsAsync(orderId, Deadline, attempt: 1);
            await PublishAsync(SagaContracts.OrderPricesMoved(orderId));
            await ShouldRestInAsync(orderId, x => x.EndingPayment);

            return orderId;
        }

        public async Task<Guid> AwaitingPriceAsync()
        {
            Guid orderId = await EndingPaymentAsync();
            await PublishAsync(SagaContracts.PaymentAttemptEnded(orderId));
            await ShouldRestInAsync(orderId, x => x.AwaitingPrice);

            return orderId;
        }

        public async Task<Guid> SecondAttemptAsync()
        {
            Guid orderId = await AwaitingPriceAsync();
            await PublishAsync(SagaContracts.OrderRepriced(orderId, NewDeadline));
            await ShouldRestInAsync(orderId, x => x.AwaitingPayment);

            return orderId;
        }

        public async Task AskWhetherThePriceStandsAsync(Guid orderId, DateTimeOffset deadline, int attempt)
        {
            clock.Now = deadline;
            await PublishAsync(new PaymentAuthorisationExpired(orderId) { ArmedFor = deadline });
            (await Sent<CheckHeldPrices>(harness, m => m.OrderId == orderId && m.Attempt == attempt)).ShouldBeTrue();
        }

        /// <summary>The first attempt's answers about the price, each delivered again.</summary>
        public async Task LateAnswersAsync(Guid orderId)
        {
            await PublishAsync(SagaContracts.OrderPriceHoldExtended(orderId, Deadline.AddMinutes(20)));
            await PublishAsync(SagaContracts.OrderPricesMoved(orderId));
            await PublishAsync(SagaContracts.OrderPriceProposed(orderId, Deadline.AddMinutes(12)));
            await PublishAsync(SagaContracts.OrderRepriced(orderId, NewDeadline));
        }

        public async Task ShouldRestInAsync(Guid orderId, Func<OrderFulfilmentSaga, State> state) =>
            (await Saga.Exists(orderId, state)).ShouldNotBeNull();

        /// <summary>Compensating on the stock alone: its release cancels the order and ends the saga.</summary>
        public async Task ShouldEndWithTheStockAsync(Guid orderId, string reason)
        {
            (await Sent<ReleaseStock>(harness, m => m.OrderId == orderId)).ShouldBeTrue();
            await ShouldRestInAsync(orderId, x => x.Compensating);

            await PublishAsync(SagaContracts.StockReleased(orderId));
            (await Sent<CancelOrder>(harness, m => m.OrderId == orderId && m.Reason == reason)).ShouldBeTrue();
            (await Saga.NotExists(orderId)).ShouldBeNull("no payment is owed a verdict");
        }

        public OrderFulfilmentState Instance(Guid orderId) => Saga.Sagas.Contains(orderId).ShouldNotBeNull();

        public AuthorisePayment[] Asked(Guid orderId) =>
        [
            .. harness.Sent
                .Select<AuthorisePayment>(m => m.Context.Message.OrderId == orderId, Spent())
                .Select(m => m.Context.Message)
        ];

        public Timer PaymentTimer(Guid orderId) =>
            Last<PaymentAuthorisationExpired>(m => m.OrderId == orderId, m => m.ArmedFor);

        public Timer EndTimer(Guid orderId) => Last<PaymentEndExpired>(m => m.OrderId == orderId, m => m.ArmedFor);

        public Timer PriceTimer(Guid orderId) => Last<PriceWaitExpired>(m => m.OrderId == orderId, m => m.ArmedFor);

        /// <summary>The timer armed last; a test's own publishes are not sends.</summary>
        private Timer Last<T>(Func<T, bool> match, Func<T, DateTimeOffset?> armedFor)
            where T : class =>
            harness.Sent
                .Select<T>(m => match(m.Context.Message), Spent())
                .Select(m => new Timer(armedFor(m.Context.Message), m.Context.Delay ?? TimeSpan.Zero))
                .Last();
    }
}

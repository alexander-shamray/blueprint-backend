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
/// <remarks>The saga's clock is fixed, so a delay is read as what is left to the instant it was armed for.</remarks>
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

    private sealed class SteppedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}

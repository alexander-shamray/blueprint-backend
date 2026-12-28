using Common.Application;
using Common.Contracts.Ordering.V2;
using Payments.Application.Orders;
using Payments.Application.Orders.RecordOrderRepriced;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>Which attempt at its first payment an order is on, and what an ended one stops (ADR-372).</summary>
public class PaymentAttemptTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly OrderId _order = OrderId.New();

    private PaymentOrderRecord Record() => new(_order, null, 42.10m, "EUR", Now, null);

    [Fact]
    public void The_first_payment_is_the_current_attempts_and_a_supplement_is_itself()
    {
        PaymentOrderRecord record = Record() with { Attempt = 3 };
        PaymentIntentId supplement = new(_order, 2);

        record.Current(PaymentIntentId.First(_order)).ShouldBe(PaymentIntentId.First(_order, 3));
        record.Current(supplement).ShouldBe(supplement);
    }

    [Fact]
    public void An_ended_attempt_ends_itself_and_no_later_one_or_supplement()
    {
        PaymentOrderRecord record = Record() with { EndedAttempt = 1, AttemptEndedAt = Now };

        record.EndedBecause(PaymentIntentId.First(_order)).ShouldBe(DeclineReasons.Repriced);
        record.EndedBecause(PaymentIntentId.First(_order, 2)).ShouldBeNull();
        record.EndedBecause(new PaymentIntentId(_order, 1)).ShouldBeNull();
    }

    [Fact]
    public void A_cancellation_is_the_reason_for_every_payment()
    {
        PaymentOrderRecord record = Record() with { EndedAttempt = 1, AttemptEndedAt = Now, CancelledAt = Now };

        record.EndedBecause(PaymentIntentId.First(_order)).ShouldBe(DeclineReasons.OrderCancelled);
        record.EndedBecause(PaymentIntentId.First(_order, 2)).ShouldBe(DeclineReasons.OrderCancelled);
        record.EndedBecause(new PaymentIntentId(_order, 1)).ShouldBe(DeclineReasons.OrderCancelled);
    }

    [Fact]
    public async Task A_repriced_order_reaches_the_store_under_its_lock()
    {
        LockingOrderStore orders = new() { Record = Record() };
        OrderRepricedHandler handler = new(new Dispatcher(new RecordOrderRepricedHandler(orders)));

        await handler.HandleAsync(
            new OrderRepriced
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = _order.Value,
                OccurredAt = Now,
                OrderId = _order.Value,
                Attempt = 2,
                TotalAmount = 50m,
                AuthorisationAmount = 56m,
                SubtotalAmount = 45m,
                DiscountAmount = 1m,
                ChargesAmount = 6m,
                TaxAmount = 8m,
                Currency = "EUR",
                PriceHeldUntil = Now.AddHours(1),
                Lines = [new RepricedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), 45m, 1m, 8m)]
            },
            TestContext.Current.CancellationToken);

        orders.Repriced.ShouldHaveSingleItem().ShouldBe((2, 50m, 56m, "EUR", 1));
    }

    private sealed class Dispatcher(RecordOrderRepricedHandler handler) : IDispatcher
    {
        public async Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct) =>
            (TResult)(object)await handler.HandleAsync((RecordOrderRepricedCommand)(object)command, ct);

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}

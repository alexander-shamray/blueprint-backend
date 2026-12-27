using Common.Contracts;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Receipts.TestSupport;
using Shouldly;
using Xunit;
using MessagingRegistration = Receipts.Infrastructure.Messaging.DependencyInjection;

namespace Receipts.Api.Tests;

/// <summary>The events §3.2 has Receipts consume, over the real broker Ordering and Payments publish into.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ReceiptsEventEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    private readonly Guid _order = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_packed_and_paid_order_has_its_content_and_one_pending_sale_receipt()
    {
        await PublishAsync(Packed(90m));
        (await ReceiptsAsync()).ShouldBe(0);

        await PublishAsync(Captured(90m));

        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM receipts.Receipts
                WHERE OrderId = {0}
                    AND Kind = 'Sale'
                    AND State = 'Pending'
                    AND RefundId IS NULL
                    AND Amount = 90
                    AND Currency = 'EUR'
                """,
                _order))
            .ShouldBe(1);
        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM receipts.Orders AS o
                    INNER JOIN receipts.OrderLines AS l
                        ON l.OrderId = o.OrderId
                    INNER JOIN receipts.OrderCharges AS c
                        ON c.OrderId = o.OrderId
                WHERE o.OrderId = {0}
                    AND o.SubtotalAmount = 92
                    AND o.PricesIncludeTax = 1
                    AND l.ProductName = N'Apples'
                    AND l.Quantity = 1.25
                    AND l.TaxRate = 0.2
                    AND c.Kind = 'delivery'
                """,
                _order))
            .ShouldBe(1, "the receipt to be issued is stated from this copy alone");
    }

    [Fact]
    public async Task A_refund_after_the_sale_has_a_receipt_of_its_own()
    {
        PaymentRefunded refunded = Refunded(5m);
        await PublishAsync(Captured(90m));
        await PublishAsync(Packed(90m));

        await PublishAsync(refunded);

        (await ReceiptsAsync()).ShouldBe(2);
        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM receipts.Receipts
                WHERE RefundId = {0}
                    AND Kind = 'Refund'
                    AND Amount = 5
                """,
                refunded.RefundId!))
            .ShouldBe(1);
    }

    [Fact]
    public async Task A_payments_channel_and_a_refunds_lines_are_kept()
    {
        var line = new RefundedLine(Guid.CreateVersion7(), 0.25m, 4m);

        await PublishAsync(Captured(90m));
        await PublishAsync(Refunded(5m) with { Channel = "card", Lines = [line] });

        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM receipts.OrderCaptures AS c
                    INNER JOIN receipts.OrderRefunds AS r
                        ON r.OrderId = c.OrderId
                    INNER JOIN receipts.OrderRefundLines AS l
                        ON l.OrderId = r.OrderId
                        AND l.RefundId = r.RefundId
                WHERE c.OrderId = {0}
                    AND c.Channel = 'card'
                    AND r.Channel = 'card'
                    AND l.LineId = {1}
                    AND l.Quantity = 0.25
                    AND l.Amount = 4
                """,
                _order,
                line.LineId))
            .ShouldBe(1);
    }

    [Fact]
    public async Task A_refund_before_the_packing_is_taken_off_the_sale_and_kept_so()
    {
        await PublishAsync(Captured(100m));
        await PublishAsync(Refunded(10m));

        await PublishAsync(Packed(90m));

        (await ReceiptsAsync()).ShouldBe(1);
        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM receipts.OrderRefunds
                WHERE OrderId = {0}
                    AND Settled = 1
                """,
                _order))
            .ShouldBe(1, "a later event must not give it a receipt as well");
    }

    [Fact]
    public async Task What_a_payment_gives_back_at_once_is_kept_until_the_supplement_completes_the_sale()
    {
        await PublishAsync(Packed(90m));
        await PublishAsync(Captured(90m) with { Returning = 20m });
        await PublishAsync(Refunded(20m));
        (await ReceiptsAsync()).ShouldBe(0);

        await PublishAsync(Captured(20m) with { Reference = "pay-2", Sequence = 1 });

        (await fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM receipts.Receipts WHERE OrderId = {0} AND Kind = 'Sale' AND Amount = 90",
                _order))
            .ShouldBe(1);
        (await ReceiptsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task The_supplements_a_packing_names_are_kept_and_the_sale_waits_for_each()
    {
        await PublishAsync(Packed(90m) with { SupplementSequences = [1] });
        await PublishAsync(Captured(90m));
        await PublishAsync(Refunded(20m));
        (await ReceiptsAsync()).ShouldBe(0);

        await PublishAsync(Captured(20m) with { Reference = "pay-2", Sequence = 1 });

        (await fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM receipts.Receipts WHERE OrderId = {0} AND Kind = 'Sale' AND Amount = 90",
                _order))
            .ShouldBe(1);
        (await ReceiptsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task A_cancelled_order_has_no_receipt()
    {
        await PublishAsync(Captured(90m));
        await PublishAsync(new OrderCancelled
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = _order,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = _order,
            CustomerId = Guid.CreateVersion7(),
            Reason = CancelReasons.CustomerRequest
        });

        await PublishAsync(Packed(90m));

        (await ReceiptsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task The_packing_and_the_capture_at_once_make_one_sale_receipt_due()
    {
        // Several orders, since one pair may be taken in turn by luck; the two events are each order's first.
        Guid[] orders = [.. Enumerable.Range(0, 10).Select(_ => Guid.CreateVersion7())];

        await Task.WhenAll(orders.SelectMany(order =>
            new[] { PublishAsync(Packed(90m, order)), PublishAsync(Captured(90m, order)) }));

        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM receipts.Receipts")).ShouldBe(orders.Length);
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(DISTINCT OrderId) FROM receipts.Receipts"))
            .ShouldBe(orders.Length);
    }

    private Task<int> ReceiptsAsync() =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM receipts.Receipts WHERE OrderId = {0}", _order);

    private OrderPacked Packed(decimal total, Guid? order = null) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order ?? _order,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = order ?? _order,
            Revision = 0,
            TotalAmount = total,
            Currency = "EUR",
            SubtotalAmount = 92m,
            DiscountAmount = 7m,
            ChargesAmount = 5m,
            TaxAmount = 15m,
            PricesIncludeTax = true,
            Charges = [new PackedCharge("delivery", 5m, 0m, "standard", 0.2m, 0.83m)],
            Lines =
            [
                new PackedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "kg", 2m, 1.25m, 73.60m)
                {
                    ProductName = "Apples",
                    DiscountAmount = 7m,
                    TaxCategory = "standard",
                    TaxRate = 0.2m,
                    TaxAmount = 14.17m
                }
            ],
            ErasedUnder = []
        };

    private PaymentCaptured Captured(decimal amount, Guid? order = null) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order ?? _order,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = order ?? _order,
            Reference = "pay-1",
            Amount = amount,
            Currency = "EUR",
            Channel = "card"
        };

    private PaymentRefunded Refunded(decimal amount) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = _order,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = _order,
            Reference = "pay-1",
            Amount = amount,
            Currency = "EUR",
            RefundId = Guid.CreateVersion7()
        };

    /// <summary>Publishes as the owner would, and waits for the delivery's inbox row.</summary>
    private async Task PublishAsync<T>(T message)
        where T : class, IIntegrationEvent
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IPublishEndpoint publisher = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();

        // Bounded: a broker refusing the exchange's declaration leaves the publish waiting with no answer.
        using CancellationTokenSource budget =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(DeliveryBudget);

        await publisher.Publish(
            message,
            c =>
            {
                c.MessageId = message.MessageId;
                c.CorrelationId = message.CorrelationId;
            },
            budget.Token);

        // The row commits after the consumer returns, so it is a wait for the delivery and not for the publish.
        while (!(await fixture.InboxAsync(message.MessageId)).Any(r => r.Endpoint == MessagingRegistration.EventsQueue))
            await Task.Delay(TimeSpan.FromMilliseconds(100), budget.Token);
    }
}

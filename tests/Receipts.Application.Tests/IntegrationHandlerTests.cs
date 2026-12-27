using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Receipts.Application.Orders.EndErasedOrder;
using Receipts.Application.Orders.RecordOrderCancelled;
using Receipts.Application.Orders.RecordOrderPacked;
using Receipts.Application.Orders.RecordPaymentCaptured;
using Receipts.Application.Orders.RecordPaymentRefunded;
using Receipts.Application.Privacy;
using Shouldly;
using Xunit;

namespace Receipts.Application.Tests;

/// <summary>The integration handlers against a recording dispatcher, since each is one dispatch.</summary>
public class IntegrationHandlerTests
{
    private static readonly DateTimeOffset OccurredAt = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    private readonly RecordingDispatcher _dispatcher = new();
    private readonly Guid _order = Guid.CreateVersion7();

    [Fact]
    public async Task A_packing_dispatches_the_content_with_every_figure_it_states()
    {
        var line = new PackedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "kg", 2m, 1.25m, 73.60m)
        {
            ProductName = "Apples",
            DiscountAmount = 7m,
            TaxCategory = "standard",
            TaxRate = 0.2m,
            TaxAmount = 14.17m
        };

        await new OrderPackedHandler(_dispatcher, new Erased(false)).HandleAsync(
            Packed(line) with
            {
                SubtotalAmount = 92m,
                DiscountAmount = 7m,
                ChargesAmount = 5m,
                TaxAmount = 15m,
                PricesIncludeTax = true,
                Charges = [new PackedCharge("delivery", 5m, 0m, "standard", 0.2m, 0.83m)]
            },
            CancellationToken.None);

        RecordOrderPackedCommand command = Dispatched<RecordOrderPackedCommand>();
        command.OrderId.ShouldBe(_order);
        command.PackedAt.ShouldBe(OccurredAt);
        command.Content.Currency.ShouldBe("EUR");
        command.Content.Total.ShouldBe(90m);
        command.Content.Subtotal.ShouldBe(92m);
        command.Content.DiscountTotal.ShouldBe(7m);
        command.Content.ChargesTotal.ShouldBe(5m);
        command.Content.TaxTotal.ShouldBe(15m);
        command.Content.PricesIncludeTax.ShouldBe(true);
        command.Content.Lines.ShouldHaveSingleItem().ShouldBe(
            new Domain.Orders.PackedLine(
                line.LineId,
                line.ProductId,
                "Apples",
                "kg",
                1.25m,
                73.60m,
                7m,
                "standard",
                0.2m,
                14.17m),
            "the receipt states what was packed, not what was ordered");
        command.Content.Charges.ShouldHaveSingleItem().ShouldBe(
            new Domain.Orders.PackedCharge("delivery", 5m, 0m, "standard", 0.2m, 0.83m));
    }

    [Fact]
    public async Task A_packing_from_an_older_publisher_leaves_the_figures_it_lacks_absent()
    {
        await new OrderPackedHandler(_dispatcher, new Erased(false)).HandleAsync(
            Packed(new PackedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "pcs", 1m, 1m, 90m)),
            CancellationToken.None);

        RecordOrderPackedCommand command = Dispatched<RecordOrderPackedCommand>();
        command.Content.Subtotal.ShouldBeNull();
        command.Content.TaxTotal.ShouldBeNull();
        command.Content.PricesIncludeTax.ShouldBeNull();
        command.Content.Charges.ShouldBeEmpty();
        command.Content.Lines.ShouldHaveSingleItem().TaxAmount.ShouldBeNull();
    }

    [Fact]
    public async Task A_packing_names_its_customer_and_the_requests_the_order_was_placed_under()
    {
        Guid customer = Guid.CreateVersion7();
        Guid request = Guid.CreateVersion7();

        await new OrderPackedHandler(_dispatcher, new Erased(false)).HandleAsync(
            Packed(Line()) with { CustomerId = customer, ErasedUnder = [request] },
            CancellationToken.None);

        RecordOrderPackedCommand command = Dispatched<RecordOrderPackedCommand>();
        command.CustomerId.ShouldBe(customer);
        command.ErasedUnder.ShouldBe([request]);
    }

    [Fact]
    public async Task A_packing_for_an_erased_customer_is_recorded_and_then_loses_them()
    {
        Guid customer = Guid.CreateVersion7();

        await new OrderPackedHandler(_dispatcher, new Erased(true)).HandleAsync(
            Packed(Line()) with { CustomerId = customer },
            CancellationToken.None);

        _dispatcher.Commands.Count.ShouldBe(2);
        _dispatcher.Commands[0].ShouldBeOfType<RecordOrderPackedCommand>();
        _dispatcher.Commands[1].ShouldBe(new EndErasedOrderCommand(_order, customer));
    }

    [Fact]
    public async Task A_packing_that_names_no_customer_asks_nothing_of_the_erasures()
    {
        await new OrderPackedHandler(_dispatcher, new Erased(true)).HandleAsync(Packed(Line()), CancellationToken.None);

        Dispatched<RecordOrderPackedCommand>().CustomerId.ShouldBeNull();
    }

    [Fact]
    public async Task A_cancellation_dispatches_its_record()
    {
        await new OrderCancelledHandler(_dispatcher).HandleAsync(
            new OrderCancelled
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = _order,
                OccurredAt = OccurredAt,
                OrderId = _order,
                CustomerId = Guid.CreateVersion7(),
                Reason = CancelReasons.CustomerRequest
            },
            CancellationToken.None);

        Dispatched<RecordOrderCancelledCommand>().ShouldBe(new RecordOrderCancelledCommand(_order, OccurredAt));
    }

    [Fact]
    public async Task A_packing_names_the_supplements_paid_for_the_order_or_from_an_older_publisher_none()
    {
        var handler = new OrderPackedHandler(_dispatcher, new Erased(false));

        await handler.HandleAsync(Packed(Line()) with { SupplementSequences = [1, 3] }, CancellationToken.None);
        await handler.HandleAsync(Packed(Line()), CancellationToken.None);

        _dispatcher.Commands[0].ShouldBeOfType<RecordOrderPackedCommand>().SupplementSequences.ShouldBe([1, 3]);
        _dispatcher.Commands[1].ShouldBeOfType<RecordOrderPackedCommand>().SupplementSequences.ShouldBeNull();
    }

    [Theory]
    [InlineData(null, 0, null, 0)]
    [InlineData(20, 20, 2, 2)]
    public async Task A_capture_dispatches_its_record(int? stated, int returning, int? supplement, int sequence)
    {
        await new PaymentCapturedHandler(_dispatcher).HandleAsync(
            new PaymentCaptured
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = _order,
                OccurredAt = OccurredAt,
                OrderId = _order,
                Reference = "pay-1",
                Amount = 90m,
                Currency = "EUR",
                Channel = "card",
                Returning = stated,
                Sequence = supplement
            },
            CancellationToken.None);

        Dispatched<RecordPaymentCapturedCommand>().ShouldBe(
            new RecordPaymentCapturedCommand(_order, "pay-1", 90m, "EUR", OccurredAt, "card", returning, sequence));
    }

    [Fact]
    public async Task A_refund_dispatches_its_record_under_its_own_id()
    {
        var refund = Guid.CreateVersion7();

        await new PaymentRefundedHandler(_dispatcher).HandleAsync(Refunded(refund), CancellationToken.None);

        Dispatched<RecordPaymentRefundedCommand>().ShouldBe(
            new RecordPaymentRefundedCommand(_order, refund, "pay-1", 5m, "EUR", OccurredAt));
    }

    [Fact]
    public async Task A_refund_keeps_its_channel_and_the_lines_its_sender_named()
    {
        var line = new RefundedLine(Guid.CreateVersion7(), 0.25m, 4m);

        await new PaymentRefundedHandler(_dispatcher).HandleAsync(
            Refunded(Guid.CreateVersion7()) with { Channel = "card", Lines = [line] },
            CancellationToken.None);

        RecordPaymentRefundedCommand command = Dispatched<RecordPaymentRefundedCommand>();
        command.Channel.ShouldBe("card");
        command.Lines.ShouldBe([new Domain.Orders.RefundLine(line.LineId, 0.25m, 4m)]);
    }

    [Fact]
    public async Task A_refund_with_no_id_of_its_own_is_recorded_under_its_orders()
    {
        await new PaymentRefundedHandler(_dispatcher).HandleAsync(Refunded(refund: null), CancellationToken.None);

        Dispatched<RecordPaymentRefundedCommand>().RefundId.ShouldBe(_order);
    }

    private T Dispatched<T>() => _dispatcher.Commands.ShouldHaveSingleItem().ShouldBeOfType<T>();

    private OrderPacked Packed(PackedLine line) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = _order,
            OccurredAt = OccurredAt,
            OrderId = _order,
            Revision = 0,
            TotalAmount = 90m,
            Currency = "EUR",
            Lines = [line],
            ErasedUnder = []
        };

    private PaymentRefunded Refunded(Guid? refund) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = _order,
            OccurredAt = OccurredAt,
            OrderId = _order,
            Reference = "pay-1",
            Amount = 5m,
            Currency = "EUR",
            RefundId = refund
        };

    private static PackedLine Line() => new(Guid.CreateVersion7(), Guid.CreateVersion7(), "pcs", 1m, 1m, 90m);

    private sealed class Erased(bool erased) : IErasedSubjects
    {
        public Task<bool> IsErasedAsync(
            Guid subjectId,
            IReadOnlyCollection<Guid> placedAfter,
            DateTimeOffset sourcedAt,
            CancellationToken ct) =>
            Task.FromResult(erased);
    }

    private sealed class RecordingDispatcher : IDispatcher
    {
        public List<object> Commands { get; } = [];

        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
        {
            Commands.Add(command);
            return Task.FromResult(default(TResult)!);
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            throw new NotSupportedException("no handler under test queries anything");
    }
}

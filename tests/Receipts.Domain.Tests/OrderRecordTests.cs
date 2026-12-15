using Receipts.Domain.Documents;
using Receipts.Domain.Orders;
using Shouldly;
using Xunit;

namespace Receipts.Domain.Tests;

/// <summary>ADR-354's rule for what is due, over the four events in the orders they can come in.</summary>
public class OrderRecordTests
{
    private const string Payment = "pay-1";
    private const string Supplement = "pay-2";

    private static readonly DateTimeOffset At = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    private readonly OrderRecord _order = new(OrderId.New());

    [Fact]
    public void An_order_packed_and_paid_for_makes_one_sale_receipt_due()
    {
        Pack(90m).ShouldBeEmpty("nothing is paid yet");

        Receipt sale = Capture(90m).ShouldHaveSingleItem();

        sale.Order.ShouldBe(_order.Id);
        sale.Kind.ShouldBe(ReceiptKind.Sale);
        sale.RefundId.ShouldBeNull();
        sale.Amount.ShouldBe(90m);
        sale.Currency.ShouldBe("EUR");
        sale.State.ShouldBe(ReceiptState.Pending);
        sale.DueAt.ShouldBe(At);
        _order.SaleDueAt.ShouldBe(At);
    }

    [Fact]
    public void A_payment_taken_before_the_packing_makes_the_sale_due_at_the_packing()
    {
        Capture(90m).ShouldBeEmpty("the order's content is not final yet");

        Pack(90m).ShouldHaveSingleItem().Kind.ShouldBe(ReceiptKind.Sale);
    }

    [Fact]
    public void A_refund_that_brings_a_larger_payment_down_to_the_total_is_in_the_sale_receipt()
    {
        Capture(100m);
        Refund(10m).ShouldBeEmpty();

        Receipt sale = Pack(90m).ShouldHaveSingleItem();

        sale.Kind.ShouldBe(ReceiptKind.Sale);
        sale.Amount.ShouldBe(90m);
        _order.Refunds.ShouldHaveSingleItem().Settled.ShouldBeTrue();
    }

    [Fact]
    public void That_refund_coming_after_the_packing_completes_the_sale_receipt()
    {
        Capture(100m);
        Pack(90m).ShouldBeEmpty("more was taken than the order came to");

        Refund(10m).ShouldHaveSingleItem().Kind.ShouldBe(ReceiptKind.Sale);
    }

    [Fact]
    public void A_supplement_for_a_larger_total_completes_the_sale_receipt()
    {
        Capture(90m);
        Pack(100m).ShouldBeEmpty("less was taken than the order came to");

        Receipt sale = Capture(10m, Supplement).ShouldHaveSingleItem();

        sale.Kind.ShouldBe(ReceiptKind.Sale);
        sale.Amount.ShouldBe(100m);
    }

    [Fact]
    public void Each_refund_after_the_sale_makes_a_receipt_of_its_own_due()
    {
        Pack(90m);
        Capture(90m);
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();

        Receipt one = Refund(5m, first).ShouldHaveSingleItem();
        Receipt two = Refund(85m, second).ShouldHaveSingleItem();

        one.Kind.ShouldBe(ReceiptKind.Refund);
        one.RefundId.ShouldBe(first);
        one.Amount.ShouldBe(5m);
        one.Currency.ShouldBe("EUR");
        two.RefundId.ShouldBe(second);
        two.Amount.ShouldBe(85m);
    }

    [Fact]
    public void A_refund_that_arrives_before_the_events_it_follows_still_has_a_receipt_of_its_own()
    {
        var refund = Guid.CreateVersion7();
        Refund(5m, refund).ShouldBeEmpty();
        Pack(90m).ShouldBeEmpty();

        IReadOnlyList<Receipt> due = Capture(90m);

        due.Select(r => r.Kind).ShouldBe([ReceiptKind.Sale, ReceiptKind.Refund]);
        due[0].Amount.ShouldBe(90m);
        due[1].RefundId.ShouldBe(refund);
        due[1].Amount.ShouldBe(5m);
    }

    [Fact]
    public void A_hold_released_without_a_capture_counts_for_nothing()
    {
        Capture(90m);
        Refund(90m, reference: Supplement).ShouldBeEmpty();

        Pack(90m).ShouldHaveSingleItem().Amount.ShouldBe(90m);
        _order.Refunds.ShouldHaveSingleItem().Settled.ShouldBeFalse("it returned no money a receipt could count");
    }

    [Theory]
    [InlineData(80)]
    [InlineData(100)]
    public void Money_that_is_not_the_orders_total_makes_nothing_due(int taken)
    {
        Pack(90m);

        Capture(taken).ShouldBeEmpty();
        _order.SaleDueAt.ShouldBeNull();
    }

    [Fact]
    public void Money_in_another_currency_makes_nothing_due()
    {
        Pack(90m);

        _order.Take(new Capture(Payment, 90m, "GBP", At), At).ShouldBeEmpty();
    }

    [Fact]
    public void An_order_that_came_to_nothing_has_no_receipt()
    {
        Pack(0m).ShouldBeEmpty();

        Capture(5m).ShouldBeEmpty();
        Refund(5m).ShouldBeEmpty("what was taken went back, and zero is no sale");
    }

    [Fact]
    public void A_cancelled_order_has_no_sale_receipt_and_so_no_refund_receipt()
    {
        Pack(90m);
        _order.Cancel(At);

        Capture(90m).ShouldBeEmpty();
        Refund(90m).ShouldBeEmpty();
    }

    [Fact]
    public void A_cancellation_after_the_sale_receipt_leaves_the_refund_its_own()
    {
        Pack(90m);
        Capture(90m);
        _order.Cancel(At);

        Refund(90m).ShouldHaveSingleItem().Kind.ShouldBe(ReceiptKind.Refund);
    }

    [Fact]
    public void An_event_that_comes_twice_changes_nothing()
    {
        var refund = Guid.CreateVersion7();
        Pack(90m);
        Capture(90m);
        Refund(5m, refund);
        _order.Cancel(At);

        Pack(70m).ShouldBeEmpty();
        Capture(90m).ShouldBeEmpty();
        Refund(5m, refund).ShouldBeEmpty();
        _order.Cancel(At.AddHours(1));

        _order.Total.ShouldBe(90m);
        _order.Lines.Count.ShouldBe(1);
        _order.Captures.Count.ShouldBe(1);
        _order.Refunds.Count.ShouldBe(1);
        _order.CancelledAt.ShouldBe(At);
    }

    [Fact]
    public void The_packed_content_is_kept_as_it_was_stated()
    {
        PackedContent content = Content(90m);

        _order.Pack(content, At, At);

        _order.PackedAt.ShouldBe(At);
        _order.Currency.ShouldBe(content.Currency);
        _order.Subtotal.ShouldBe(content.Subtotal);
        _order.DiscountTotal.ShouldBe(content.DiscountTotal);
        _order.ChargesTotal.ShouldBe(content.ChargesTotal);
        _order.TaxTotal.ShouldBe(content.TaxTotal);
        _order.PricesIncludeTax.ShouldBe(content.PricesIncludeTax);
        _order.Lines.ShouldBe(content.Lines);
        _order.Charges.ShouldBe(content.Charges);
    }

    private IReadOnlyList<Receipt> Pack(decimal total) => _order.Pack(Content(total), At, At);

    private IReadOnlyList<Receipt> Capture(decimal amount, string reference = Payment) =>
        _order.Take(new Capture(reference, amount, "EUR", At), At);

    private IReadOnlyList<Receipt> Refund(decimal amount, Guid? id = null, string reference = Payment) =>
        _order.Return(new Refund(id ?? Guid.CreateVersion7(), reference, amount, "EUR", At), At);

    private static PackedContent Content(decimal total) =>
        new(
            "EUR",
            total,
            Subtotal: 92m,
            DiscountTotal: 7m,
            ChargesTotal: 5m,
            TaxTotal: 15m,
            PricesIncludeTax: true,
            [
                new PackedLine(
                    Guid.CreateVersion7(),
                    Guid.CreateVersion7(),
                    "Apples",
                    "kg",
                    1.25m,
                    73.60m,
                    7m,
                    "standard",
                    0.2m,
                    14.17m)
            ],
            [new PackedCharge("delivery", 5m, 0m, "standard", 0.2m, 0.83m)]);
}

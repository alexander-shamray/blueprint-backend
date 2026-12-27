using Common.Domain;
using Receipts.Domain.Documents;
using Receipts.Domain.Documents.Events;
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
    public void A_payment_that_goes_back_in_part_at_once_leaves_the_sale_to_the_payment_still_to_come()
    {
        // The first capture alone is the total, and only 70 of it is kept.
        Pack(90m).ShouldBeEmpty();
        Capture(90m, returning: 20m).ShouldBeEmpty("20 of it goes back");
        Refund(20m).ShouldBeEmpty("70 is kept, and a supplement is still to come");

        Receipt sale = Capture(20m, Supplement).ShouldHaveSingleItem();

        sale.Kind.ShouldBe(ReceiptKind.Sale);
        sale.Amount.ShouldBe(90m);
        sale.Payments.ShouldBe([new ReceiptPayment(Payment, 70m), new ReceiptPayment(Supplement, 20m)]);
        Refund(5m).ShouldHaveSingleItem().Kind.ShouldBe(ReceiptKind.Refund);
    }

    [Fact]
    public void Those_events_make_the_one_sale_receipt_due_in_every_order_they_can_come_in()
    {
        foreach (int[] turn in Orders([0, 1, 2, 3]))
        {
            var order = new OrderRecord(OrderId.New());
            Func<IReadOnlyList<Receipt>>[] events =
            [
                () => order.Pack(Content(90m), At, At),
                () => order.Take(new Capture(Payment, 90m, "EUR", At, Returning: 20m), At),
                () => order.Return(new Refund(Guid.CreateVersion7(), Payment, 20m, "EUR", At), At),
                () => order.Take(new Capture(Supplement, 20m, "EUR", At), At)
            ];

            foreach (int early in turn[..^1])
                events[early]().ShouldBeEmpty($"in the order {string.Join(", ", turn)}");

            Receipt sale = events[turn[^1]]().ShouldHaveSingleItem($"in the order {string.Join(", ", turn)}");
            sale.Kind.ShouldBe(ReceiptKind.Sale);
            sale.Amount.ShouldBe(90m);
        }
    }

    [Fact]
    public void A_payment_that_states_no_return_waits_for_the_supplement_the_packing_names()
    {
        // The first payment took the total by itself; what an amendment took off it is returned by a later refund.
        foreach (int[] turn in Orders([0, 1, 2, 3]))
        {
            var order = new OrderRecord(OrderId.New());
            Func<IReadOnlyList<Receipt>>[] events =
            [
                () => order.Pack(Content(90m), At, At, supplementSequences: [1]),
                () => order.Take(new Capture(Payment, 90m, "EUR", At, Sequence: 0), At),
                () => order.Return(new Refund(Guid.CreateVersion7(), Payment, 20m, "EUR", At), At),
                () => order.Take(new Capture(Supplement, 20m, "EUR", At, Sequence: 1), At)
            ];

            foreach (int early in turn[..^1])
                events[early]().ShouldBeEmpty($"in the order {string.Join(", ", turn)}");

            Receipt sale = events[turn[^1]]().ShouldHaveSingleItem($"in the order {string.Join(", ", turn)}");
            sale.Kind.ShouldBe(ReceiptKind.Sale);
            sale.Amount.ShouldBe(90m);
            sale.Payments.ShouldBe(
                [new ReceiptPayment(Payment, 70m), new ReceiptPayment(Supplement, 20m)],
                ignoreOrder: true);
        }
    }

    [Fact]
    public void Each_supplement_the_packing_names_is_waited_for_and_one_that_took_nothing_counts()
    {
        Pack(90m, supplements: [1, 3]);
        Capture(90m, sequence: 0).ShouldBeEmpty();
        Capture(0m, Supplement, sequence: 1).ShouldBeEmpty("the third payment is still to come");

        Capture(0m, "pay-4", sequence: 3).ShouldHaveSingleItem().Payments.ShouldBe([new ReceiptPayment(Payment, 90m)]);
    }

    [Fact]
    public void A_supplement_the_packing_does_not_name_stands_in_for_none_it_does()
    {
        Pack(90m, supplements: [2]);
        Capture(90m, sequence: 0);
        Capture(20m, Supplement, sequence: 1);

        Refund(20m, reference: Supplement).ShouldBeEmpty("it was given back, and the second is still to come");

        Capture(0m, "pay-3", sequence: 2).ShouldHaveSingleItem().Amount.ShouldBe(90m);
    }

    [Fact]
    public void A_supplement_alone_does_not_make_the_sale_due_before_the_first_payment()
    {
        Pack(90m, supplements: [1]);

        Capture(90m, Supplement, sequence: 1).ShouldBeEmpty();
    }

    [Fact]
    public void An_order_packed_without_a_supplement_waits_for_its_first_payment_alone()
    {
        Pack(90m, supplements: []);

        Capture(90m, sequence: 0).ShouldHaveSingleItem().Kind.ShouldBe(ReceiptKind.Sale);
    }

    [Fact]
    public void A_capture_kept_without_its_sequence_may_be_any_payment_the_packing_names()
    {
        Capture(70m);
        Capture(20m, Supplement);

        Pack(90m, supplements: [1]).ShouldHaveSingleItem().Amount.ShouldBe(90m);
    }

    [Fact]
    public void One_such_capture_stands_in_for_one_payment_and_no_more()
    {
        Capture(90m);
        Pack(90m, supplements: [1]).ShouldBeEmpty();
        Refund(20m).ShouldBeEmpty();

        Capture(20m, Supplement, sequence: 1).ShouldHaveSingleItem().Amount.ShouldBe(90m);
    }

    [Fact]
    public void A_refund_beside_the_one_a_payment_stated_has_a_receipt_of_its_own()
    {
        var goodwill = Guid.CreateVersion7();
        Capture(100m, returning: 10m);
        Refund(5m, goodwill);
        Refund(10m);

        IReadOnlyList<Receipt> due = Pack(90m);

        due.Select(r => r.Kind).ShouldBe([ReceiptKind.Sale, ReceiptKind.Refund]);
        due[0].Amount.ShouldBe(90m);
        due[1].RefundId.ShouldBe(goodwill);
    }

    [Fact]
    public void What_a_payment_stated_may_come_back_in_parts()
    {
        Pack(90m);
        Capture(100m, returning: 10m);
        Refund(4m).ShouldBeEmpty();

        Refund(6m).ShouldHaveSingleItem().Amount.ShouldBe(90m);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_payment_after_the_sale_that_goes_straight_back_makes_no_receipt_due(bool refundFirst)
    {
        Pack(90m);
        Capture(90m).ShouldHaveSingleItem();

        if (refundFirst)
        {
            Refund(20m, reference: Supplement).ShouldBeEmpty();
            Capture(20m, Supplement, returning: 20m).ShouldBeEmpty();
        }
        else
        {
            Capture(20m, Supplement, returning: 20m).ShouldBeEmpty();
            Refund(20m, reference: Supplement).ShouldBeEmpty("the sale never counted it");
        }

        Refund(20m).ShouldHaveSingleItem().Kind.ShouldBe(ReceiptKind.Refund);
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
        _order.Cancel(At, At);

        Capture(90m).ShouldBeEmpty();
        Refund(90m).ShouldBeEmpty();
    }

    [Fact]
    public void A_cancellation_after_the_sale_receipt_leaves_the_refund_its_own()
    {
        Pack(90m);
        Capture(90m);
        _order.Cancel(At, At);

        Refund(90m).ShouldHaveSingleItem().Kind.ShouldBe(ReceiptKind.Refund);
    }

    [Fact]
    public void An_event_that_comes_twice_changes_nothing()
    {
        var refund = Guid.CreateVersion7();
        Pack(90m);
        Capture(90m);
        Refund(5m, refund);
        _order.Cancel(At, At);

        Pack(70m).ShouldBeEmpty();
        Capture(90m).ShouldBeEmpty();
        Refund(5m, refund).ShouldBeEmpty();
        _order.Cancel(At.AddHours(1), At);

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

    [Fact]
    public void A_sale_receipt_names_what_each_payment_paid_of_it()
    {
        Capture(90m);
        Capture(20m, Supplement);
        Refund(10m);

        Receipt sale = Pack(100m).ShouldHaveSingleItem();

        sale.Payments.ShouldBe(
            [new ReceiptPayment(Payment, 80m), new ReceiptPayment(Supplement, 20m)],
            "a refund inside the sale comes off the payment it returned");
    }

    [Fact]
    public void A_payment_given_back_whole_inside_the_sale_is_not_on_its_receipt()
    {
        Capture(90m);
        Capture(20m, Supplement);
        Refund(20m, reference: Supplement);

        Pack(90m).ShouldHaveSingleItem().Payments.ShouldBe([new ReceiptPayment(Payment, 90m)]);
    }

    [Fact]
    public void A_refund_receipt_names_the_payment_it_returned()
    {
        Pack(90m);
        Capture(90m);

        Refund(5m).ShouldHaveSingleItem().Payments.ShouldBe([new ReceiptPayment(Payment, 5m)]);
    }

    [Fact]
    public void Each_receipt_names_the_channel_its_payment_came_by()
    {
        Pack(90m);
        _order.Take(new Capture(Payment, 60m, "EUR", At, "card"), At);
        Receipt sale = _order.Take(new Capture(Supplement, 30m, "EUR", At, "cash"), At).ShouldHaveSingleItem();

        sale.Payments.ShouldBe([new ReceiptPayment(Payment, 60m, "card"), new ReceiptPayment(Supplement, 30m, "cash")]);
        Return(5m, channel: "card").Payments.ShouldBe([new ReceiptPayment(Payment, 5m, "card")]);
        Return(5m).Payments.ShouldBe(
            [new ReceiptPayment(Payment, 5m, "card")],
            "a refund whose event states no channel went back by its capture's");
    }

    [Fact]
    public void A_refund_of_less_that_names_lines_states_them_from_the_packed_ones()
    {
        PackedContent content = Content(90m);
        _order.Pack(content, At, At);
        Capture(90m);

        Receipt refund = Return(5m, lines: [new RefundLine(content.Lines[0].LineId, 0.25m, 4m)]);

        _order.StatedOn(refund).ShouldBeNull();
        _order.ReturnedOn(refund).ShouldBe([new ReturnedLine(content.Lines[0], 0.25m, 4m)]);
    }

    [Fact]
    public void A_sale_a_refund_by_amount_and_one_of_the_whole_state_no_returned_line()
    {
        PackedContent content = Content(90m);
        _order.Pack(content, At, At);
        Receipt sale = Capture(90m).ShouldHaveSingleItem();

        _order.ReturnedOn(sale).ShouldNotBeNull().ShouldBeEmpty();
        _order.ReturnedOn(Return(5m)).ShouldNotBeNull().ShouldBeEmpty();
        _order.ReturnedOn(Return(90m, lines: [new RefundLine(content.Lines[0].LineId, 1m, 90m)]))
            .ShouldNotBeNull()
            .ShouldBeEmpty("the whole order is stated as the sale was");
    }

    [Theory]
    [InlineData(true, 1.5)]
    [InlineData(false, 1)]
    public void A_refund_that_names_what_was_not_packed_can_state_nothing(bool known, decimal quantity)
    {
        PackedContent content = Content(90m);
        _order.Pack(content, At, At);
        Capture(90m);
        Guid line = known ? content.Lines[0].LineId : Guid.CreateVersion7();

        _order.ReturnedOn(Return(5m, lines: [new RefundLine(line, quantity, 5m)])).ShouldBeNull();
    }

    [Theory]
    [InlineData(90, true)]
    [InlineData(5, false)]
    public void A_refund_states_the_lines_only_where_it_returns_the_whole(int amount, bool stated)
    {
        Pack(90m);
        Receipt sale = Capture(90m).ShouldHaveSingleItem();
        Receipt refund = Refund(amount).ShouldHaveSingleItem();

        _order.StatedOn(sale).ShouldNotBeNull().Total.ShouldBe(90m);
        (_order.StatedOn(refund) is not null).ShouldBe(stated);
    }

    [Fact]
    public void A_line_of_which_nothing_was_packed_is_on_no_receipt()
    {
        PackedContent content = Content(90m);
        PackedLine missing = content.Lines[0] with { LineId = Guid.CreateVersion7(), Quantity = 0m };
        _order.Pack(content with { Lines = [.. content.Lines, missing] }, At, At);

        Receipt sale = Capture(90m).ShouldHaveSingleItem();

        _order.StatedOn(sale)!.Lines.ShouldBe(content.Lines);
        _order.StatedOn(sale)!.Charges.ShouldBe(content.Charges);
    }

    [Fact]
    public void An_issued_receipt_keeps_what_the_channel_called_it_and_is_announced()
    {
        Receipt sale = Sale();
        FiscalRecord record = new("fsc-1", At.AddMinutes(1), "https://fiscal.example.test/1", "code");

        _order.Issue(sale, record, At.AddMinutes(2));

        sale.State.ShouldBe(ReceiptState.Issued);
        sale.FiscalReference.ShouldBe("fsc-1");
        sale.IssuedAt.ShouldBe(At.AddMinutes(1));
        sale.VerificationUrl.ShouldBe("https://fiscal.example.test/1");
        sale.VerificationCode.ShouldBe("code");
        sale.EndedAt.ShouldBe(At.AddMinutes(2));
        _order.DomainEvents.ShouldBe(
            [new ReceiptIssuedDomainEvent(_order.Id, sale.Id, ReceiptKind.Sale, At.AddMinutes(2))]);
    }

    [Fact]
    public void A_refused_receipt_keeps_the_reason_and_is_announced_as_failed()
    {
        Receipt sale = Sale();

        _order.Refuse(sale, "unknown-tax-category", At);

        sale.State.ShouldBe(ReceiptState.Refused);
        sale.RefusalReason.ShouldBe("unknown-tax-category");
        sale.EndedAt.ShouldBe(At);
        sale.FiscalReference.ShouldBeNull();
        _order.DomainEvents.ShouldBe(
            [new ReceiptFailedDomainEvent(_order.Id, sale.Id, ReceiptKind.Sale, ReceiptState.Refused, At)]);
    }

    [Fact]
    public void An_abandoned_receipt_is_announced_as_failed()
    {
        Receipt sale = Sale();

        _order.Abandon(sale, At);

        sale.State.ShouldBe(ReceiptState.Abandoned);
        sale.RefusalReason.ShouldBeNull();
        _order.DomainEvents.ShouldBe(
            [new ReceiptFailedDomainEvent(_order.Id, sale.Id, ReceiptKind.Sale, ReceiptState.Abandoned, At)]);
    }

    [Fact]
    public void A_receipt_that_has_ended_does_not_end_again()
    {
        Receipt sale = Sale();
        _order.Refuse(sale, "unknown-tax-category", At);

        Should.Throw<DomainException>(() => _order.Issue(sale, new FiscalRecord("fsc-1", At, null, null), At));
        Should.Throw<DomainException>(() => _order.Refuse(sale, "closed", At));
        Should.Throw<DomainException>(() => _order.Abandon(sale, At));

        sale.State.ShouldBe(ReceiptState.Refused);
        _order.DomainEvents.ShouldHaveSingleItem();
    }

    private Receipt Sale()
    {
        Pack(90m);
        return Capture(90m).ShouldHaveSingleItem();
    }

    [Fact]
    public void Each_event_that_adds_to_the_record_moves_its_last_one_and_a_repeat_does_not()
    {
        var refund = new Refund(Guid.CreateVersion7(), Payment, 5m, "EUR", At);
        var capture = new Capture(Payment, 90m, "EUR", At);
        Action<DateTimeOffset>[] events =
        [
            now => _order.Take(capture, now),
            now => _order.Pack(Content(90m), At, now),
            now => _order.Return(refund, now),
            now => _order.Cancel(At, now)
        ];

        for (int i = 0; i < events.Length; i++)
        {
            events[i](At.AddDays(i));
            _order.LastEventAt.ShouldBe(At.AddDays(i));
        }

        foreach (Action<DateTimeOffset> again in events)
            again(At.AddYears(1));

        _order.LastEventAt.ShouldBe(At.AddDays(3), "a redelivery is nothing new, and must not lengthen the window");
    }

    [Fact]
    public void A_packing_names_the_orders_customer_and_a_repeat_changes_neither()
    {
        var customer = Guid.CreateVersion7();
        var request = Guid.CreateVersion7();

        _order.Pack(Content(90m), At, At, customer, [request]);
        _order.Pack(Content(90m), At, At, Guid.CreateVersion7(), []);

        _order.CustomerId.ShouldBe(customer);
        _order.ErasedUnder.ShouldBe([request]);
    }

    private IReadOnlyList<Receipt> Pack(decimal total, IReadOnlyList<int>? supplements = null) =>
        _order.Pack(Content(total), At, At, supplementSequences: supplements);

    private IReadOnlyList<Receipt> Capture(
        decimal amount,
        string reference = Payment,
        decimal returning = 0m,
        int? sequence = null) =>
        _order.Take(new Capture(reference, amount, "EUR", At, Returning: returning, Sequence: sequence), At);

    private static IEnumerable<int[]> Orders(int[] of) =>
        of.Length == 1
            ? [of]
            : of.SelectMany(first => Orders([.. of.Where(i => i != first)]).Select(rest => (int[])[first, .. rest]));

    private IReadOnlyList<Receipt> Refund(decimal amount, Guid? id = null, string reference = Payment) =>
        _order.Return(new Refund(id ?? Guid.CreateVersion7(), reference, amount, "EUR", At), At);

    private Receipt Return(decimal amount, string? channel = null, IReadOnlyList<RefundLine>? lines = null) =>
        _order
            .Return(new Refund(Guid.CreateVersion7(), Payment, amount, "EUR", At, channel, lines), At)
            .ShouldHaveSingleItem();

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

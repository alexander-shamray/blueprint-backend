// Removed with: Ordering
using Common.Application;
using Common.Contracts.Ordering.V2;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Web.Bff.Orders;
using Xunit;
using MessagingRegistration = Web.Bff.Messaging.DependencyInjection;

namespace Web.Bff.Tests;

/// <summary>The read against rows the real handlers wrote: ownership, the keyset and each page's lines.</summary>
[Collection(nameof(BffIntegrationCollection))]
public sealed class OrderReaderTests(BffServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _buyer = Guid.CreateVersion7();

    private OrderReader Reader => fixture.Factory.Services.GetRequiredService<OrderReader>();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task The_list_returns_the_caller_s_orders_newest_first_and_nobody_else_s()
    {
        Guid first = Guid.CreateVersion7();
        Guid second = Guid.CreateVersion7();
        Guid theirs = Guid.CreateVersion7();

        await fixture.DeliverAsync(OrderEvents.Placed(first, _buyer, At));
        await fixture.DeliverAsync(OrderEvents.Placed(second, _buyer, At.AddMinutes(1)));
        await fixture.DeliverAsync(OrderEvents.Placed(theirs, Guid.CreateVersion7(), At.AddMinutes(2)));

        CursorPage<OrderSummary> page = await Reader.ListAsync(_buyer, null, OrderPage.DefaultLimit, locale: null, Ct);

        page.Items.Select(o => o.OrderId).ShouldBe([second, first], "newest first by FirstSeenAt (spec, section 1)");
        page.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task A_row_no_Ordering_event_has_reached_is_listed_for_nobody_and_found_for_nobody()
    {
        Guid unowned = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.Authorised(unowned, At));

        (await Reader.ListAsync(_buyer, null, OrderPage.DefaultLimit, locale: null, Ct)).Items.ShouldBeEmpty();
        (await Reader.FindAsync(_buyer, unowned, locale: null, Ct)).Error.ShouldBe(OrderReadErrors.NotFound);
    }

    [Fact]
    public async Task Another_buyer_s_order_and_an_unknown_id_are_the_same_answer()
    {
        Guid theirs = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.Placed(theirs, Guid.CreateVersion7(), At));

        Result<OrderDetail> owned = await Reader.FindAsync(_buyer, theirs, locale: null, Ct);
        Result<OrderDetail> unknown = await Reader.FindAsync(_buyer, Guid.CreateVersion7(), locale: null, Ct);

        owned.Error.ShouldBe(OrderReadErrors.NotFound, "403 would confirm the order exists (§10.7)");
        unknown.Error.ShouldBe(owned.Error);
    }

    [Fact]
    public async Task A_page_boundary_between_two_orders_seen_at_one_instant_neither_repeats_nor_skips()
    {
        Guid a = Guid.CreateVersion7();
        Guid b = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.Placed(a, _buyer, At));
        await fixture.DeliverAsync(OrderEvents.Placed(b, _buyer, At));

        // The handlers stamp FirstSeenAt from the clock; forcing a tie is the case the id tiebreaker exists for.
        await fixture.ExecuteAsync("UPDATE bff.Orders SET FirstSeenAt = {0} WHERE OrderId IN ({1}, {2})", At, a, b);

        CursorPage<OrderSummary> first = await Reader.ListAsync(_buyer, null, 1, locale: null, Ct);
        CursorPage<OrderSummary> second = await Reader.ListAsync(_buyer, first.NextCursor, 1, locale: null, Ct);

        first.NextCursor.ShouldNotBeNull();
        second.NextCursor.ShouldBeNull();
        first.Items.Concat(second.Items).Select(o => o.OrderId).ShouldBe([a, b], ignoreOrder: true);
    }

    [Fact]
    public async Task A_page_s_lines_and_names_arrive_with_it()
    {
        Guid order = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.Published(OrderEvents.Lamp, "Walnut desk lamp", At));
        await fixture.DeliverAsync(OrderEvents.Placed(order, _buyer, At));

        OrderSummary listed =
            (await Reader.ListAsync(_buyer, null, OrderPage.DefaultLimit, locale: null, Ct)).Items.Single();

        listed.Total.ShouldBe(new Money(OrderEvents.Total, OrderEvents.Currency));
        OrderLineSummary line = listed.Lines.ShouldHaveSingleItem();
        line.ProductName.ShouldBe("Walnut desk lamp");
        line.LineTotal.Amount.ShouldBe(OrderEvents.Total);
    }

    [Fact]
    public async Task Each_order_on_one_page_carries_its_own_lines_and_no_other()
    {
        Guid older = Guid.CreateVersion7();
        Guid newer = Guid.CreateVersion7();
        Guid olderProduct = Guid.CreateVersion7();
        Guid newerProduct = Guid.CreateVersion7();

        await fixture.DeliverAsync(
            OrderEvents.Placed(older, _buyer, At) with
            {
                Lines = [new PlacedLine(Guid.CreateVersion7(), olderProduct, "C62", 1, 5m)]
            });
        await fixture.DeliverAsync(
            OrderEvents.Placed(newer, _buyer, At.AddMinutes(1)) with
            {
                Lines =
                [
                    new PlacedLine(Guid.CreateVersion7(), newerProduct, "C62", 2, 7m),
                    new PlacedLine(Guid.CreateVersion7(), olderProduct, "C62", 4, 9m)
                ]
            });

        IReadOnlyList<OrderSummary> items =
            (await Reader.ListAsync(_buyer, null, OrderPage.DefaultLimit, locale: null, Ct)).Items;

        items.Select(o => o.OrderId).ShouldBe([newer, older]);
        items[0].Lines.Select(l => l.ProductId).ShouldBe([newerProduct, olderProduct]);
        items[1].Lines.Select(l => l.ProductId).ShouldBe([olderProduct]);
    }

    [Fact]
    public async Task A_product_published_before_the_queue_existed_has_a_null_name()
    {
        Guid order = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.Placed(order, _buyer, At));

        (await Reader.FindAsync(_buyer, order, locale: null, Ct))
            .Value.Lines.ShouldHaveSingleItem().ProductName.ShouldBeNull();
    }

    [Theory]
    [InlineData("de-AT", "Eichen-Schreibtischlampe (AT)")]
    [InlineData("de-CH", "Eichen-Schreibtischlampe")]
    [InlineData("fr", "Oak desk lamp")]
    [InlineData(null, "Oak desk lamp")]
    public async Task A_line_reads_the_caller_s_locale_s_name_else_its_language_s_else_the_product_s_own(
        string? locale,
        string expected)
    {
        Guid order = Guid.CreateVersion7();
        await fixture.DeliverAsync(
            OrderEvents.Renamed(
                OrderEvents.Lamp,
                "Oak desk lamp",
                At,
                new Dictionary<string, string>
                {
                    ["de"] = "Eichen-Schreibtischlampe",
                    ["de-AT"] = "Eichen-Schreibtischlampe (AT)"
                }),
            MessagingRegistration.ProductNamesQueue);
        await fixture.DeliverAsync(OrderEvents.Placed(order, _buyer, At));

        (await Reader.ListAsync(_buyer, null, OrderPage.DefaultLimit, locale, Ct))
            .Items.Single().Lines.ShouldHaveSingleItem().ProductName.ShouldBe(expected);
        (await Reader.FindAsync(_buyer, order, locale, Ct))
            .Value.Lines.ShouldHaveSingleItem().ProductName.ShouldBe(expected);
    }

    [Fact]
    public async Task An_owned_row_only_a_cancellation_reached_is_listed_with_no_lines_and_no_total()
    {
        Guid order = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.Cancelled(order, _buyer, At));

        OrderSummary listed =
            (await Reader.ListAsync(_buyer, null, OrderPage.DefaultLimit, locale: null, Ct)).Items.Single();

        listed.Status.ShouldBe(BuyerStatuses.Cancelled);
        listed.Total.ShouldBeNull();
        listed.Lines.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_detail_carries_the_payment_the_shipment_and_the_row_s_own_instant()
    {
        Guid order = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.Placed(order, _buyer, At));
        await fixture.DeliverAsync(OrderEvents.Authorised(order, At.AddSeconds(5)));
        await fixture.DeliverAsync(OrderEvents.Confirmed(order, _buyer, At.AddSeconds(6)));
        await fixture.DeliverAsync(OrderEvents.Dispatched(order, At.AddDays(1)));

        OrderDetail detail = (await Reader.FindAsync(_buyer, order, locale: null, Ct)).Value;

        detail.Status.ShouldBe(BuyerStatuses.Dispatched);
        detail.Payment.ShouldBe(
            new PaymentFacts(
                At.AddSeconds(5),
                new Money(OrderEvents.Total, OrderEvents.Currency),
                RefundedAmount: null));
        detail.Shipment.ShouldBe(new ShipmentFacts(OrderEvents.TrackingNumber, At.AddDays(1), DeliveredAt: null));
        detail.AsOf.ShouldBe((await fixture.OrderAsync(order))!.AsOf);
    }

    [Fact]
    public async Task The_detail_says_when_the_newest_receipt_was_issued()
    {
        Guid order = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.Placed(order, _buyer, At));
        (await Reader.FindAsync(_buyer, order, locale: null, Ct)).Value.ReceiptIssuedAt.ShouldBeNull();

        await fixture.DeliverAsync(
            OrderEvents.ReceiptIssued(order, At.AddHours(3)),
            MessagingRegistration.ReceiptsQueue);

        (await Reader.FindAsync(_buyer, order, locale: null, Ct)).Value.ReceiptIssuedAt.ShouldBe(At.AddHours(3));
    }

    [Fact]
    public async Task The_detail_carries_what_was_ordered_beside_what_was_packed()
    {
        Guid order = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.Placed(order, _buyer, At));
        await fixture.DeliverAsync(OrderEvents.Amended(order, At.AddHours(1), quantity: 2));
        (await Reader.FindAsync(_buyer, order, locale: null, Ct)).Value.PackedAt.ShouldBeNull();

        await fixture.DeliverAsync(
            OrderEvents.Packed(order, At.AddHours(2), revision: 1, quantity: 2),
            MessagingRegistration.PackingsQueue);

        OrderDetail detail = (await Reader.FindAsync(_buyer, order, locale: null, Ct)).Value;
        detail.AuthorisationAmount.ShouldBe(new Money(OrderEvents.AuthorisationAmount, OrderEvents.Currency));
        detail.PackedAt.ShouldBe(At.AddHours(2));
        detail.Status.ShouldBe(BuyerStatuses.Placed, "packing is no status of its own (E.6.10)");
        OrderLineDetail line = detail.Lines.ShouldHaveSingleItem();
        (line.LineId, line.Unit, line.OrderedQuantity, line.Quantity).ShouldBe((OrderEvents.LampLine, "C62", 3m, 2m));
    }

    [Fact]
    public async Task The_detail_says_what_the_total_is_made_of_as_the_event_gave_it()
    {
        Guid order = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.PlacedInParts(order, _buyer, At));

        OrderDetail detail = (await Reader.FindAsync(_buyer, order, locale: null, Ct)).Value;

        BreakdownFacts parts = detail.Breakdown.ShouldNotBeNull();
        (parts.Subtotal, parts.Discount, parts.ChargesTotal, parts.Tax, parts.PricesIncludeTax)
            .ShouldBe((Of(OrderEvents.Total), Of(5m), Of(4.50m), Of(9.91m), true));
        parts.Charges.ShouldHaveSingleItem()
            .ShouldBe(new ChargeFacts("delivery", Of(4.50m), Of(0m), Of(0.75m), 0.2m));
        OrderLineDetail line = detail.Lines.ShouldHaveSingleItem();
        (line.LineTotal, line.Discount, line.Tax, line.TaxRate)
            .ShouldBe((Of(OrderEvents.Total), Of(5m), Of(9.16m), 0.2m));

        static Money Of(decimal amount) => new(amount, OrderEvents.Currency);
    }

    [Fact]
    public async Task The_detail_shows_a_replaced_line_at_zero_and_its_replacement_as_never_ordered()
    {
        Guid order = Guid.CreateVersion7();
        var candle = Guid.CreateVersion7();
        var candleLine = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.Placed(order, _buyer, At));

        await fixture.DeliverAsync(OrderEvents.Amended(order, At.AddHours(1)) with
        {
            TotalAmount = 10m,
            Lines =
            [
                new AmendedLine(OrderEvents.LampLine, OrderEvents.Lamp, "C62", 3, 0, 19.99m),
                new AmendedLine(candleLine, candle, "C62", 0, 2, 5m) { ReplacesLineId = OrderEvents.LampLine }
            ]
        });

        OrderDetail detail = (await Reader.FindAsync(_buyer, order, locale: null, Ct)).Value;
        detail.Lines.Select(l => (l.LineId, l.ProductId, l.OrderedQuantity, l.Quantity))
            .ShouldBe([(OrderEvents.LampLine, OrderEvents.Lamp, 3m, 0m), (candleLine, candle, 0m, 2m)]);
    }

    [Fact]
    public async Task Both_reads_give_back_a_fractional_quantity_as_it_was_placed()
    {
        // ADR-282's column holds the thousandth a measured unit may have.
        Guid order = Guid.CreateVersion7();
        await fixture.DeliverAsync(OrderEvents.Placed(order, _buyer, At, quantity: 1.25m));

        (await Reader.ListAsync(_buyer, null, OrderPage.DefaultLimit, locale: null, Ct))
            .Items.ShouldHaveSingleItem().Lines.ShouldHaveSingleItem();
        (await Reader.FindAsync(_buyer, order, locale: null, Ct))
            .Value.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(1.25m);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
